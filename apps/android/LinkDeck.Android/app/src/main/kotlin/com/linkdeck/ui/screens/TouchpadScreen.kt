package com.linkdeck.ui.screens

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Mouse
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.linkdeck.plugins.InputPlugin
import kotlinx.coroutines.delay
import kotlinx.coroutines.channels.Channel
import kotlin.math.roundToInt

// Keep fractional travel between frames. Coalesce motion so clicks and keys have room on the connection.
private class PointerMotion(val input: InputPlugin, val deviceId: String) {
    val updates = Channel<Unit>(Channel.CONFLATED)
    var movement = Offset.Zero
    var wheel = 0f
    fun flush() {
        val x = movement.x.roundToInt()
        val y = movement.y.roundToInt()
        if (x != 0 || y != 0) {
            input.sendMouseMove(deviceId, x, y)
            movement -= Offset(x.toFloat(), y.toFloat())
        }
        val scroll = wheel.roundToInt()
        if (scroll != 0) {
            input.sendMouseScroll(deviceId, scroll)
            wheel -= scroll
        }
    }
}

@Composable
internal fun ControlPad(input: InputPlugin?, deviceId: String, enabled: Boolean, modifier: Modifier) {
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val motion = remember(input, deviceId, enabled) {
        if (input != null && enabled) PointerMotion(input, deviceId) else null
    }
    var dragging by remember(motion) { mutableStateOf(false) }
    fun release() {
        if (!dragging) return
        motion?.flush()
        input?.sendMouseUp(deviceId)
        dragging = false
    }
    DisposableEffect(lifecycle, motion) {
        val observer = LifecycleEventObserver { _, event -> if (event == Lifecycle.Event.ON_PAUSE) release() }
        lifecycle.addObserver(observer)
        onDispose {
            lifecycle.removeObserver(observer)
            release()
        }
    }
    val gesture = Modifier.pointerInput(motion) {
        if (motion == null) return@pointerInput
        awaitEachGesture {
            val first = awaitFirstDown(requireUnconsumed = false)
            val slop = viewConfiguration.touchSlop
            var scrolling = false
            var moved = false
            var total = Offset.Zero
            var maxTravel = 0f
            do {
                val event = awaitPointerEvent()
                val down = event.changes.filter { it.pressed }
                if (down.isEmpty()) {
                    motion.flush()
                    if (!moved && !dragging && event.changes.first().uptimeMillis - first.uptimeMillis < 260L)
                        motion.input.sendMouseClick(deviceId, scrolling)
                    break
                }
                if (down.size >= 2 && !scrolling) {
                    scrolling = true
                    total = Offset.Zero
                    motion.flush()
                }
                // Never convert the remaining finger of a scroll into a pointer jump.
                if (down.size == (if (scrolling) 2 else 1) && down.all { it.previousPressed }) {
                    var delta = Offset.Zero
                    for (finger in down) delta += finger.position - finger.previousPosition
                    delta /= down.size.toFloat()
                    total += delta
                    maxTravel = maxOf(maxTravel, total.getDistance())
                    if (moved || maxTravel >= slop || dragging) {
                        val travel = if (moved) delta else total
                        moved = true
                        if (scrolling) motion.wheel -= travel.y * 1.5f
                        else motion.movement += travel * 1.4f
                        motion.updates.trySend(Unit)
                    }
                }
                event.changes.forEach { it.consume() }
            } while (true)
        }
    }
    LaunchedEffect(motion) {
        if (motion != null) for (update in motion.updates) {
            motion.flush()
            delay(24)
        }
    }
    val colors = MaterialTheme.colorScheme
    val shape = RoundedCornerShape(22.dp)
    Column(modifier, verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Box(Modifier.fillMaxWidth().weight(1f).background(colors.surfaceVariant.copy(alpha = .45f), shape)
            .border(1.dp, if (dragging) colors.primary else colors.outlineVariant, shape)
            .semantics { contentDescription = "Touchpad. Tap to click, use two fingers to scroll or right click." }
            .then(gesture), contentAlignment = Alignment.Center) {
            if (dragging) Text("Dragging", color = colors.primary)
            else Icon(Icons.Default.Mouse, null, tint = colors.onSurfaceVariant.copy(alpha = .45f))
        }
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            fun click(right: Boolean) {
                motion?.flush()
                input?.sendMouseClick(deviceId, right)
            }
            OutlinedButton({ click(false) }, Modifier.weight(1f).height(48.dp), enabled = enabled && !dragging,
                contentPadding = PaddingValues(0.dp)) { Text("Left click") }
            FilledTonalButton({
                if (dragging) release() else {
                    motion?.flush()
                    dragging = input?.sendMouseDown(deviceId) == true
                }
            }, Modifier.weight(1f).height(48.dp), enabled = enabled, contentPadding = PaddingValues(0.dp)) {
                Text(if (dragging) "Release" else "Drag")
            }
            OutlinedButton({ click(true) }, Modifier.weight(1f).height(48.dp), enabled = enabled && !dragging,
                contentPadding = PaddingValues(0.dp)) { Text("Right click") }
        }
    }
}
