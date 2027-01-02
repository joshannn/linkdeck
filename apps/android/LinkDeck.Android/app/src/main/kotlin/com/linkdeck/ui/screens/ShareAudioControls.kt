package com.linkdeck.ui.screens

import androidx.compose.material.icons.filled.ArrowDropDown
import androidx.compose.material.icons.Icons
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import com.linkdeck.plugins.PlaybackTarget
import com.linkdeck.plugins.VolumePlugin
import com.linkdeck.protocol.PacketType
import com.linkdeck.service.LinkDeckService
import kotlinx.coroutines.delay
import kotlin.math.roundToInt

@Composable
internal fun ShareAudioControls(service: LinkDeckService, deviceId: String, phoneSource: Boolean, status: String) {
    val share = service.screenSharePlugin
    val route by share.route.collectAsState()
    val volume = remember(service) { service.pluginManager.getPlugin("volume") as? VolumePlugin }
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        if (status.isNotBlank()) Text(status, style = MaterialTheme.typography.bodySmall)
        route?.let { current ->
            Text("Play sound on", style = MaterialTheme.typography.titleSmall)
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                PlaybackTarget.entries.forEach { target ->
                    FilterChip(modifier = Modifier.weight(1f), selected = current.target == target,
                        onClick = { share.routeSound(target, current.delayMs) },
                        enabled = !current.pending, label = { Text(target.label, style = MaterialTheme.typography.labelMedium) })
                }
            }
            current.warning?.let { Text(it, color = MaterialTheme.colorScheme.error) }
            Text(if (phoneSource) "PC only temporarily mutes phone media."
                else "Phone only temporarily mutes the Windows output.",
                style = MaterialTheme.typography.bodySmall)
            if (phoneSource && current.target == PlaybackTarget.BOTH) {
                var slider by remember(current.delayMs, current.pending) { mutableFloatStateOf(current.delayMs.toFloat()) }
                Text("Delay Windows sound · ${slider.roundToInt()} ms", style = MaterialTheme.typography.titleSmall)
                Slider(value = slider, onValueChange = { slider = it }, valueRange = 0f..500f, steps = 49,
                    enabled = !current.pending,
                    onValueChangeFinished = { share.routeSound(current.target, slider.roundToInt()) })
                Text("If the PC plays first, increase the delay until both match.", style = MaterialTheme.typography.bodySmall)
            }
        }
        if (volume != null) {
            Text("Windows output", style = MaterialTheme.typography.titleSmall)
            WindowsOutputPicker(volume, deviceId)
            Text("Changes the Windows default for all apps.", style = MaterialTheme.typography.bodySmall)
        }
    }
}

@Composable
internal fun WindowsOutputPicker(volume: VolumePlugin, deviceId: String, modifier: Modifier = Modifier) {
    Column(modifier) {
        val peers by volume.byPeer.collectAsState()
        val connections by volume.connections.collectAsState()
        val peer = connections[deviceId]
        val available = peer != null && peer.allows(PacketType.VOLUME_STATE, false) &&
            peer.allows(PacketType.VOLUME_SET, true)
        val outputs = if (available) peers[peer]?.outputDevices.orEmpty() else emptyList()
        val selected = outputs.firstOrNull { it.isDefault }
        var expanded by remember(peer) { mutableStateOf(false) }
        var requested by remember(peer) { mutableStateOf<String?>(null) }
        var failed by remember(peer) { mutableStateOf(false) }
        LaunchedEffect(peer, volume, available) {
            if (peer == null || !peer.allows(PacketType.VOLUME_STATE, false)) return@LaunchedEffect
            do {
                volume.requestPcVolumeState(deviceId)
                delay(2500)
            } while (available)
        }
        LaunchedEffect(peer, requested, selected?.deviceId) {
            if (requested != null) {
                if (selected?.deviceId != requested) {
                    delay(4000)
                    failed = true
                }
                requested = null
            }
        }
        Box {
            OutlinedButton(onClick = {
                if (available) volume.requestPcVolumeState(deviceId)
                expanded = true
            }, modifier = Modifier.fillMaxWidth()) {
                Text(if (requested != null) "Switching…" else selected?.name ?: "Output",
                    maxLines = 1, overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f, fill = false))
                Icon(Icons.Default.ArrowDropDown, "Change Windows output")
            }
            DropdownMenu(expanded = expanded, onDismissRequest = { expanded = false }) {
                if (outputs.isEmpty()) DropdownMenuItem(text = { Text("No outputs. Check Volume access.") },
                    onClick = { expanded = false })
                outputs.forEach { output ->
                    DropdownMenuItem(text = { Text(if (output.isDefault) "✓  " + output.name else output.name) },
                        onClick = {
                            expanded = false
                            failed = false
                            requested = output.deviceId
                            volume.setOutputDevice(deviceId, output.deviceId)
                        })
                }
            }
        }
        if (failed) Text("Switch failed. Check the device and Volume access.", color = MaterialTheme.colorScheme.error)
    }
}
