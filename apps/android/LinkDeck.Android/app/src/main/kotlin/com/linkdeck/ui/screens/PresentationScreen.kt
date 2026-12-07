package com.linkdeck.ui.screens

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.automirrored.filled.ArrowForward
import androidx.compose.material.icons.filled.Fullscreen
import androidx.compose.material.icons.filled.VisibilityOff
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.linkdeck.plugins.InputPlugin
import com.linkdeck.service.LinkDeckService

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun PresentationScreen(
    service: LinkDeckService?,
    deviceId: String,
    onBack: () -> Unit
) {
    val inputPlugin = remember(service) { service?.pluginManager?.getPlugin("input") as? InputPlugin }
    val haptic = LocalHapticFeedback.current

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text("Presentation Remote") },
                navigationIcon = {
                    IconButton(onClick = onBack) {
                        Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Back")
                    }
                }
            )
        }
    ) { padding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(padding)
                .padding(20.dp),
            verticalArrangement = Arrangement.spacedBy(16.dp)
        ) {
            Button(
                onClick = {
                    haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                    inputPlugin?.sendPresentationNext(deviceId)
                },
                modifier = Modifier
                    .weight(1.4f)
                    .fillMaxWidth()
            ) {
                Text("NEXT SLIDE", fontSize = 22.sp)
                Icon(Icons.AutoMirrored.Filled.ArrowForward, contentDescription = null, modifier = Modifier.size(32.dp))
            }

            OutlinedButton(
                onClick = {
                    haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                    inputPlugin?.sendPresentationPrevious(deviceId)
                },
                modifier = Modifier
                    .weight(1f)
                    .fillMaxWidth()
            ) {
                Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = null, modifier = Modifier.size(28.dp))
                Text("  PREVIOUS SLIDE", fontSize = 18.sp)
            }

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(12.dp)
            ) {
                OutlinedButton(
                    onClick = {
                        haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                        inputPlugin?.sendPresentationStart(deviceId)
                    },
                    modifier = Modifier.weight(1f).height(58.dp)
                ) {
                    Icon(Icons.Default.Fullscreen, null)
                    Text(" Start (F5)")
                }

                OutlinedButton(
                    onClick = {
                        haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                        inputPlugin?.sendPresentationBlank(deviceId)
                    },
                    modifier = Modifier.weight(1f).height(58.dp)
                ) {
                    Icon(Icons.Default.VisibilityOff, null)
                    Text(" Blank Screen")
                }
            }

            OutlinedButton(
                onClick = { inputPlugin?.sendSpecialKey(deviceId, "ESC") },
                modifier = Modifier.fillMaxWidth().height(52.dp)
            ) {
                Text("End Slideshow (ESC)")
            }
            Spacer(Modifier.height(4.dp))
        }
    }
}
