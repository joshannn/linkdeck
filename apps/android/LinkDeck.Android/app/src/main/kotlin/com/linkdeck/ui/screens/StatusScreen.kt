package com.linkdeck.ui.screens

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material3.Card
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.linkdeck.plugins.PcStatus
import com.linkdeck.plugins.PcVolumeState
import com.linkdeck.plugins.StatusPlugin
import com.linkdeck.plugins.VolumePlugin
import com.linkdeck.service.LinkDeckService
import kotlinx.coroutines.delay

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun StatusScreen(
    service: LinkDeckService?,
    deviceId: String,
    onBack: () -> Unit
) {
    val statusPlugin = remember(service) { service?.pluginManager?.getPlugin("status") as? StatusPlugin }
    val volumePlugin = remember(service) { service?.pluginManager?.getPlugin("volume") as? VolumePlugin }
    val pcStatus by statusPlugin?.pcStatusFlow?.collectAsState() ?: remember { mutableStateOf(PcStatus()) }
    val peer = volumePlugin?.connections?.collectAsState()?.value?.get(deviceId)
    val volumes = volumePlugin?.byPeer?.collectAsState()?.value
    val pcVolume = peer?.let { volumes?.get(it) } ?: PcVolumeState()

    LaunchedEffect(deviceId) {
        while (true) {
            statusPlugin?.requestPcStatus(deviceId)
            volumePlugin?.requestPcVolumeState(deviceId)
            delay(5000L)
        }
    }

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text("PC Status") },
                navigationIcon = {
                    IconButton(onClick = onBack) {
                        Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Back")
                    }
                },
                actions = {
                    IconButton(onClick = {
                        statusPlugin?.requestPcStatus(deviceId)
                        volumePlugin?.requestPcVolumeState(deviceId)
                    }) {
                        Icon(Icons.Default.Refresh, contentDescription = "Refresh")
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
            StatusCard("System") {
                InfoRow("PC Name", pcStatus.name.ifEmpty { "—" })
                InfoRow("Local IP", pcStatus.ip.ifEmpty { "—" })
                InfoRow("Logged-in User", pcStatus.user.ifEmpty { "—" })
                InfoRow("OS Version", pcStatus.osVersion.ifEmpty { "Windows" })
                InfoRow("Uptime", formatUptime(pcStatus.uptimeSeconds))
                InfoRow("Master Volume", if (pcVolume.masterMuted) "${pcVolume.masterLevel}% (Muted)" else "${pcVolume.masterLevel}%")
            }

            StatusCard("CPU Usage: ${pcStatus.cpuPercent}%") {
                Spacer(Modifier.height(6.dp))
                LinearProgressIndicator(
                    progress = { (pcStatus.cpuPercent / 100f).coerceIn(0f, 1f) },
                    modifier = Modifier.fillMaxWidth().height(10.dp)
                )
            }

            StatusCard("Memory (RAM): ${pcStatus.ram.percent}%") {
                Spacer(Modifier.height(6.dp))
                LinearProgressIndicator(
                    progress = { (pcStatus.ram.percent / 100f).coerceIn(0f, 1f) },
                    modifier = Modifier.fillMaxWidth().height(10.dp)
                )
                Spacer(Modifier.height(6.dp))
                Text(
                    "${pcStatus.ram.usedMb} MB / ${pcStatus.ram.totalMb} MB",
                    style = MaterialTheme.typography.bodySmall
                )
            }

            if (pcStatus.battery.hasBattery) {
                StatusCard("Battery: ${pcStatus.battery.level}%") {
                    Spacer(Modifier.height(6.dp))
                    LinearProgressIndicator(
                        progress = { (pcStatus.battery.level / 100f).coerceIn(0f, 1f) },
                        modifier = Modifier.fillMaxWidth().height(10.dp)
                    )
                    Spacer(Modifier.height(6.dp))
                    Text(if (pcStatus.battery.isCharging) "Charging / AC Plugged In" else "On Battery")
                }
            } else {
                StatusCard("Power Source") {
                    Text("Desktop / AC Powered (No battery)")
                }
            }
        }
    }
}

@Composable
private fun StatusCard(title: String, content: @Composable () -> Unit) {
    Card(modifier = Modifier.fillMaxWidth()) {
        Column(modifier = Modifier.padding(16.dp)) {
            Text(title, style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)
            Spacer(Modifier.height(6.dp))
            content()
        }
    }
}

@Composable
private fun InfoRow(label: String, value: String) {
    Row(
        modifier = Modifier.fillMaxWidth().padding(vertical = 2.dp),
        horizontalArrangement = Arrangement.SpaceBetween
    ) {
        Text(label, color = MaterialTheme.colorScheme.onSurfaceVariant)
        Text(value, fontWeight = FontWeight.Medium)
    }
}

private fun formatUptime(sec: Long): String {
    val d = sec / 86400
    val h = (sec % 86400) / 3600
    val m = (sec % 3600) / 60
    return if (d > 0) "${d}d ${h}h ${m}m" else "${h}h ${m}m"
}
