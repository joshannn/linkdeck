package com.linkdeck.ui.screens

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.automirrored.filled.Send
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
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
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.linkdeck.plugins.InputPlugin
import com.linkdeck.service.LinkDeckService

@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
fun KeyboardScreen(
    service: LinkDeckService?,
    deviceId: String,
    onBack: () -> Unit
) {
    val inputPlugin = remember(service) { service?.pluginManager?.getPlugin("input") as? InputPlugin }
    var textInput by remember { mutableStateOf("") }
    var ctrlChecked by remember { mutableStateOf(false) }
    var altChecked by remember { mutableStateOf(false) }
    var shiftChecked by remember { mutableStateOf(false) }
    var winChecked by remember { mutableStateOf(false) }

    fun sendKeyWithModifiers(key: String) {
        val mods = buildList {
            if (ctrlChecked) add("ctrl")
            if (altChecked) add("alt")
            if (shiftChecked) add("shift")
            if (winChecked) add("win")
        }
        if (mods.isEmpty()) {
            inputPlugin?.sendSpecialKey(deviceId, key)
        } else {
            inputPlugin?.sendKeyCombo(deviceId, key, mods)
        }
    }

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text("Remote Keyboard") },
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
                .padding(16.dp)
                .verticalScroll(rememberScrollState()),
            verticalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically
            ) {
                OutlinedTextField(
                    value = textInput,
                    onValueChange = { textInput = it },
                    label = { Text("Type text to send to PC") },
                    modifier = Modifier.weight(1f)
                )
                Spacer(Modifier.width(8.dp))
                Button(onClick = {
                    if (textInput.isNotEmpty()) {
                        inputPlugin?.sendText(deviceId, textInput)
                        textInput = ""
                    }
                }) {
                    Icon(Icons.AutoMirrored.Filled.Send, contentDescription = "Send")
                }
            }

            Text("Modifiers", style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.Bold)
            FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                FilterChip(selected = ctrlChecked, onClick = { ctrlChecked = !ctrlChecked }, label = { Text("Ctrl") })
                FilterChip(selected = altChecked, onClick = { altChecked = !altChecked }, label = { Text("Alt") })
                FilterChip(selected = shiftChecked, onClick = { shiftChecked = !shiftChecked }, label = { Text("Shift") })
                FilterChip(selected = winChecked, onClick = { winChecked = !winChecked }, label = { Text("Win") })
            }

            HorizontalDivider()
            Text("Quick Shortcuts", style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.Bold)
            FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(onClick = { inputPlugin?.sendKeyCombo(deviceId, "TAB", listOf("alt")) }) { Text("Alt+Tab") }
                OutlinedButton(onClick = { inputPlugin?.sendKeyCombo(deviceId, "C", listOf("ctrl")) }) { Text("Ctrl+C") }
                OutlinedButton(onClick = { inputPlugin?.sendKeyCombo(deviceId, "V", listOf("ctrl")) }) { Text("Ctrl+V") }
                OutlinedButton(onClick = { inputPlugin?.sendKeyCombo(deviceId, "X", listOf("ctrl")) }) { Text("Ctrl+X") }
                OutlinedButton(onClick = { inputPlugin?.sendKeyCombo(deviceId, "Z", listOf("ctrl")) }) { Text("Ctrl+Z") }
                OutlinedButton(onClick = { inputPlugin?.sendKeyCombo(deviceId, "A", listOf("ctrl")) }) { Text("Ctrl+A") }
            }

            HorizontalDivider()
            Text("Navigation & Special Keys", style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.Bold)
            FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                listOf("ESC", "TAB", "ENTER", "BACKSPACE", "SPACE", "WIN", "DEL", "HOME", "END", "PGUP", "PGDN").forEach { key ->
                    OutlinedButton(onClick = { sendKeyWithModifiers(key) }) { Text(key) }
                }
            }

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceEvenly
            ) {
                OutlinedButton(onClick = { sendKeyWithModifiers("LEFT") }) { Text("←") }
                OutlinedButton(onClick = { sendKeyWithModifiers("UP") }) { Text("↑") }
                OutlinedButton(onClick = { sendKeyWithModifiers("DOWN") }) { Text("↓") }
                OutlinedButton(onClick = { sendKeyWithModifiers("RIGHT") }) { Text("→") }
            }

            HorizontalDivider()
            Text("Function Keys", style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.Bold)
            FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                (1..12).forEach { idx ->
                    val fKey = "F$idx"
                    OutlinedButton(onClick = { sendKeyWithModifiers(fKey) }) { Text(fKey) }
                }
            }
        }
    }
}
