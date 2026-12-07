package com.linkdeck.ui.components

import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.VolumeMute
import androidx.compose.material.icons.filled.VolumeUp
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Slider
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.delay
import kotlin.math.roundToInt

@Composable
fun VolumeSlider(
    label: String,
    level: Int,
    isMuted: Boolean,
    onLevelChange: (Int) -> Unit,
    onMuteToggle: () -> Unit,
    modifier: Modifier = Modifier
) {
    var sliderValue by remember(label) { mutableFloatStateOf(level.toFloat()) }
    var isDragging by remember(label) { mutableStateOf(false) }
    var inputSequence by remember(label) { mutableIntStateOf(0) }

    LaunchedEffect(level, inputSequence, isDragging) {
        if (isDragging) return@LaunchedEffect
        delay(400L)
        if (!isDragging) sliderValue = level.toFloat()
    }

    Row(
        modifier = modifier
            .fillMaxWidth()
            .padding(vertical = 4.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        IconButton(onClick = onMuteToggle) {
            Icon(
                imageVector = if (isMuted || level == 0) Icons.Default.VolumeMute else Icons.Default.VolumeUp,
                contentDescription = if (isMuted) "Unmute" else "Mute",
                tint = if (isMuted) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.primary
            )
        }

        Slider(
            value = sliderValue,
            onValueChange = {
                sliderValue = it
                isDragging = true
                inputSequence++
                onLevelChange(it.roundToInt())
            },
            onValueChangeFinished = { isDragging = false },
            valueRange = 0f..100f,
            modifier = Modifier.weight(1f)
        )

        Text(
            text = "${sliderValue.roundToInt()}%",
            style = MaterialTheme.typography.bodySmall,
            modifier = Modifier.padding(start = 8.dp)
        )
    }
}
