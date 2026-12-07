package com.linkdeck.ui.components

import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.IntSize

/**
 * Advanced gesture surface for the media player screen:
 * - Single tap = Play / Pause
 * - Double tap on right half = Next track (or seek +10s)
 * - Double tap on left half = Previous track (or seek -10s)
 * - Vertical drag / swipe = Volume adjustment
 * - Long press = Mute toggle
 * - Emits tactile haptic feedback on each confirmed gesture.
 */
@Composable
fun GesturePlayerView(
    modifier: Modifier = Modifier,
    onSingleTap: () -> Unit,
    onDoubleTapLeft: () -> Unit,
    onDoubleTapRight: () -> Unit,
    onVolumeDrag: (deltaY: Float) -> Unit,
    onLongPress: () -> Unit,
    content: @Composable () -> Unit
) {
    val haptic = LocalHapticFeedback.current
    val density = LocalDensity.current.density
    val currentOnSingleTap = rememberUpdatedState(onSingleTap)
    val currentOnDoubleTapLeft = rememberUpdatedState(onDoubleTapLeft)
    val currentOnDoubleTapRight = rememberUpdatedState(onDoubleTapRight)
    val currentOnVolumeDrag = rememberUpdatedState(onVolumeDrag)
    val currentOnLongPress = rememberUpdatedState(onLongPress)
    var viewSize by remember { mutableFloatStateOf(0f) }
    var totalDragY by remember { mutableFloatStateOf(0f) }
    val currentViewSize = rememberUpdatedState(viewSize)

    Box(
        modifier = modifier
            .onGloballyPositioned { coordinates ->
                viewSize = coordinates.size.width.toFloat()
            }
            .pointerInput(Unit) {
                detectTapGestures(
                    onTap = {
                        haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                        currentOnSingleTap.value()
                    },
                    onDoubleTap = { offset: Offset ->
                        haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                        if (offset.x < currentViewSize.value / 2f) {
                            currentOnDoubleTapLeft.value()
                        } else {
                            currentOnDoubleTapRight.value()
                        }
                    },
                    onLongPress = {
                        haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                        currentOnLongPress.value()
                    }
                )
            }
            .pointerInput(Unit) {
                detectDragGestures(
                    onDragStart = { totalDragY = 0f },
                    onDrag = { change, dragAmount ->
                        change.consume()
                        totalDragY += dragAmount.y
                        val step = (-totalDragY / (density * 12f)).toInt()
                        if (step != 0) {
                            currentOnVolumeDrag.value(step * 12f)
                            totalDragY += step * density * 12f
                        }
                    }
                )
            }
    ) {
        content()
    }
}
