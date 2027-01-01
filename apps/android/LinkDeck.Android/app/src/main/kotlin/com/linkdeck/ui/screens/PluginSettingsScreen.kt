package com.linkdeck.ui.screens

import android.widget.Toast
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Card
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.TextButton
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import com.linkdeck.protocol.FeatureEvent
import java.text.DateFormat
import java.util.Date
import kotlinx.coroutines.delay
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import com.linkdeck.service.LinkDeckService

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun PluginSettingsScreen(
    service: LinkDeckService?,
    deviceId: String,
    onBack: () -> Unit
) {
    if (service == null) return
    val pairedDevices by service.pairingManager.pairedDevices.collectAsState()
    val device = pairedDevices.firstOrNull { it.deviceId == deviceId }
    val connections by service.connectionManager.activeConnections.collectAsState()
    val discovered by service.discoveryManager.discoveredDevices.collectAsState()
    val connection = connections[deviceId]?.takeIf { device?.connectionPaused == false &&
        it.remoteFingerprint.equals(device.certFingerprint, true) }
    val status = when {
        device?.connectionPaused == true -> "Paused"
        connection != null -> "Connected"
        else -> "Offline"
    }
    var events by remember(connection) { mutableStateOf(emptyList<FeatureEvent>()) }
    var health by remember(deviceId, connection) { mutableStateOf("") }
    LaunchedEffect(deviceId, connection, device?.connectionPaused) {
        while (device != null && !device.connectionPaused) {
            events = connection?.activity?.snapshot().orEmpty()
            health = when {
                connection != null -> {
                    val ping = connection.roundTripTimeMs.get().takeIf { it > 0 }?.let { "$it ms" } ?: "measuring"
                    "Ping $ping · Last packet ${connection.lastContactMs / 1000} s ago"
                }
                service.connectionManager.retryPending(deviceId) -> "Retrying automatically"
                else -> "Waiting for discovery"
            }
            delay(1000)
        }
    }
    val time = remember { DateFormat.getTimeInstance(DateFormat.MEDIUM) }
    var confirm by remember(deviceId, device?.certFingerprint) { mutableStateOf<String?>(null) }
    fun report(ok: Boolean) {
        if (!ok) Toast.makeText(service, "Could not save changes. Reopen this device and retry.", Toast.LENGTH_LONG).show()
    }
    val allPlugins = remember(service) {
        service.pluginManager.getAllPlugins().map { it.name }.sorted()
    }

    if (confirm != null && device != null) {
        val forget = confirm == "forget"
        AlertDialog(
            onDismissRequest = { confirm = null },
            title = { Text(if (forget) "Forget ${device.deviceName}?" else "Revoke all permissions?") },
            text = { Text(if (forget) "Remove this pairing from this phone. Pair again to reconnect."
                else "Stop sending and receiving all features for ${device.deviceName}. Pairing will stay in place.") },
            confirmButton = {
                TextButton(onClick = {
                    confirm = null
                    val ok = if (forget) service.connectionManager.unpairDevice(device)
                        else service.pairingManager.revokeAll(device)
                    report(ok)
                    if (ok && forget) onBack()
                }) { Text(if (forget) "Forget" else "Revoke all", color = MaterialTheme.colorScheme.error) }
            },
            dismissButton = { TextButton(onClick = { confirm = null }) { Text("Cancel") } }
        )
    }

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text("Device privacy") },
                navigationIcon = {
                    IconButton(onClick = onBack) {
                        Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Back")
                    }
                }
            )
        }
    ) { padding ->
        LazyColumn(
            modifier = Modifier
                .fillMaxSize()
                .padding(padding)
                .padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp)
        ) {
            if (device == null) {
                item { Text("This device is no longer paired.") }
                return@LazyColumn
            }
            item {
                Card(Modifier.fillMaxWidth()) {
                    Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Text(device.deviceName, style = MaterialTheme.typography.titleLarge)
                        Text(status, color = MaterialTheme.colorScheme.primary)
                        if (!device.connectionPaused && health.isNotEmpty()) Text(health, style = MaterialTheme.typography.bodySmall)
                        Text("Last connected · ${DateFormat.getDateTimeInstance().format(Date(device.lastSeen))}",
                            style = MaterialTheme.typography.bodySmall)
                        Text("Device ID", style = MaterialTheme.typography.labelMedium)
                        Text(device.deviceId, style = MaterialTheme.typography.bodySmall)
                        Text("Certificate fingerprint", style = MaterialTheme.typography.labelMedium)
                        Text(device.certFingerprint, style = MaterialTheme.typography.bodySmall)
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            OutlinedButton(onClick = {
                                val ok = if (connection != null) service.connectionManager.pauseDevice(device)
                                    else service.connectionManager.reconnectDevice(device, discovered[deviceId])
                                report(ok)
                                if (ok && connection == null) Toast.makeText(service, "Looking for device on the network", Toast.LENGTH_SHORT).show()
                            }) { Text(if (connection != null) "Disconnect" else if (device.connectionPaused) "Resume" else "Reconnect") }
                            TextButton(onClick = { confirm = "forget" }) { Text("Forget", color = MaterialTheme.colorScheme.error) }
                        }
                        Text("Disconnect pauses automatic connections until you resume, even after restart.",
                            style = MaterialTheme.typography.bodySmall)
                    }
                }
            }
            item {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("Permissions", Modifier.weight(1f), style = MaterialTheme.typography.titleMedium)
                    TextButton(onClick = { confirm = "revoke" }) { Text("Revoke all") }
                }
                val received = allPlugins.count { it in device.enabledPlugins }
                val sent = allPlugins.count { it in device.sendPlugins }
                Text("Local grants · Receive $received/${allPlugins.size} · Send $sent/${allPlugins.size}")
                Text("Changes save immediately. Send includes replies. Screen sharing needs both directions and separate input access for control.",
                    style = MaterialTheme.typography.bodySmall)
                if (connection == null) Text("Access inactive while ${status.lowercase()}.", style = MaterialTheme.typography.bodySmall)
            }
            item {
                HorizontalDivider()
                Text("Feature access", style = MaterialTheme.typography.titleMedium)
            }
            items(allPlugins) { pluginName ->
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Column(Modifier.weight(1f)) {
                        Text(pluginName.replaceFirstChar { it.uppercase() }, style = MaterialTheme.typography.bodyLarge)
                        Text(when (connection?.capabilities?.contains(pluginName)) {
                            true -> "Advertised by PC"
                            false -> "Not advertised"
                            null -> "Capability unknown"
                        }, style = MaterialTheme.typography.bodySmall)
                    }
                    for (sending in listOf(false, true)) {
                        Column(horizontalAlignment = Alignment.CenterHorizontally) {
                            Text(if (sending) "Send" else "Receive", style = MaterialTheme.typography.labelSmall)
                            val allowed = if (sending) device.sendPlugins else device.enabledPlugins
                            Switch(
                                modifier = Modifier.semantics {
                                    contentDescription = "${if (sending) "Send" else "Receive"} $pluginName"
                                },
                                checked = pluginName in allowed,
                                onCheckedChange = { checked ->
                                    if (!service.pairingManager.setPluginEnabled(deviceId, pluginName, checked, sending, device.certFingerprint)) {
                                        Toast.makeText(service, "Could not save permission", Toast.LENGTH_SHORT).show()
                                    }
                                }
                            )
                        }
                    }
                }
            }
            item {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("Recent activity", Modifier.weight(1f), style = MaterialTheme.typography.titleMedium)
                    TextButton(enabled = events.isNotEmpty(), onClick = {
                        connection?.activity?.clear()
                        events = emptyList()
                    }) { Text("Clear") }
                }
                Text("Current connection only. Feature traffic excludes message and file contents.",
                    style = MaterialTheme.typography.bodySmall)
                if (events.isEmpty()) Text("No recent activity")
            }
            items(events) { event ->
                val direction = if (event.sending) "Send" else "Receive"
                val result = if (event.allowed) "Allowed" else "Blocked"
                Text("${time.format(Date(event.timestamp))} · ${event.feature} · $direction · $result ×${event.count}",
                    style = MaterialTheme.typography.bodySmall)
            }
        }
    }
}
