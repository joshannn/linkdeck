package com.linkdeck.ui.screens

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Keyboard
import androidx.compose.material.icons.filled.PresentToAll
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import com.linkdeck.plugins.InputPlugin
import com.linkdeck.service.LinkDeckService
import kotlin.math.abs
import kotlin.math.roundToInt

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun TouchpadScreen(
    service: LinkDeckService?,
    deviceId: String,
    onBack: () -> Unit,
    onOpenKeyboard: () -> Unit,
    onOpenPresentation: () -> Unit
) {
    val inputPlugin = remember(service) { service?.pluginManager?.getPlugin("input") as? InputPlugin }
    var dragLocked by remember { mutableStateOf(false) }

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text("Remote Touchpad") },
                navigationIcon = {
                    IconButton(onClick = onBack) {
                        Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Back")
                    }
                },
                actions = {
                    IconButton(onClick = onOpenKeyboard) {
                        Icon(Icons.Default.Keyboard, contentDescription = "Keyboard")
                    }
                    IconButton(onClick = onOpenPresentation) {
                        Icon(Icons.Default.PresentToAll, contentDescription = "Presentation")
                    }
                }
            )
        }
    ) { padding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(padding)
                .padding(16.dp)
        ) {
            Box(
                modifier = Modifier
                    .weight(1f)
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(16.dp))
                    .background(MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.55f))
                    .border(1.dp, MaterialTheme.colorScheme.outlineVariant, RoundedCornerShape(16.dp))
                    .pointerInput(deviceId) {
                        awaitPointerEventScope {
                            var moved = false
                            var maxPointers = 0
                            var downTime = 0L
                            var lastYAvg = 0f

                            while (true) {
                                val event = awaitPointerEvent()
                                val pressedCount = event.changes.count { it.pressed }

                                if (pressedCount > 0 && maxPointers == 0) {
                                    moved = false
                                    maxPointers = pressedCount
                                    downTime = System.currentTimeMillis()
                                    lastYAvg = event.changes.filter { it.pressed }.map { it.position.y }.average().toFloat()
                                } else if (pressedCount > maxPointers) {
                                    maxPointers = pressedCount
                                }

                                if (pressedCount == 1) {
                                    val c = event.changes.firstOrNull { it.pressed }
                                    if (c != null) {
                                        val dx = c.position.x - c.previousPosition.x
                                        val dy = c.position.y - c.previousPosition.y
                                        if (abs(dx) > 1.5f || abs(dy) > 1.5f) {
                                            moved = true
                                            inputPlugin?.sendMouseMove(deviceId, (dx * 1.4f).roundToInt(), (dy * 1.4f).roundToInt())
                                            c.consume()
                                        }
                                    }
                                } else if (pressedCount >= 2) {
                                    val yAvg = event.changes.filter { it.pressed }.map { it.position.y }.average().toFloat()
                                    val deltaY = yAvg - lastYAvg
                                    if (abs(deltaY) > 6f) {
                                        moved = true
                                        inputPlugin?.sendMouseScroll(deviceId, (-deltaY * 1.5f).roundToInt())
                                        lastYAvg = yAvg
                                    }
                                    event.changes.forEach { it.consume() }
                                }

                                if (pressedCount == 0 && maxPointers > 0) {
                                    val elapsed = System.currentTimeMillis() - downTime
                                    if (!moved && elapsed < 260L) {
                                        if (maxPointers >= 2) {
                                            inputPlugin?.sendMouseClick(deviceId, isRightClick = true)
                                        } else {
                                            inputPlugin?.sendMouseClick(deviceId, isRightClick = false)
                                        }
                                    }
                                    maxPointers = 0
                                }
                            }
                        }
                    },
                contentAlignment = Alignment.Center
            ) {
                Text(
                    text = "Move: 1 finger\nClick: Tap\nRight-Click: 2-finger tap\nScroll: 2-finger slide",
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    textAlign = TextAlign.Center
                )
            }

            Spacer(Modifier.height(12.dp))

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(10.dp)
            ) {
                OutlinedButton(
                    onClick = { inputPlugin?.sendMouseClick(deviceId, isRightClick = false) },
                    modifier = Modifier.weight(1f).height(52.dp)
                ) { Text("Left Click") }

                Button(
                    onClick = {
                        dragLocked = !dragLocked
                        if (dragLocked) {
                            inputPlugin?.sendMouseDown(deviceId, isRight = false)
                        } else {
                            inputPlugin?.sendMouseUp(deviceId, isRight = false)
                        }
                    },
                    colors = ButtonDefaults.buttonColors(
                        containerColor = if (dragLocked) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.secondary
                    ),
                    modifier = Modifier.height(52.dp)
                ) {
                    Text(if (dragLocked) "Release Drag" else "Drag")
                }

                OutlinedButton(
                    onClick = { inputPlugin?.sendMouseClick(deviceId, isRightClick = true) },
                    modifier = Modifier.weight(1f).height(52.dp)
                ) { Text("Right Click") }
            }
        }
    }
}
