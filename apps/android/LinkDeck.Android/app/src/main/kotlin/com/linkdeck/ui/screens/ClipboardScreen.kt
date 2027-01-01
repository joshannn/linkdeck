package com.linkdeck.ui.screens

import android.widget.Toast
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.material3.TextButton
import androidx.compose.runtime.setValue
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.ContentCopy
import androidx.compose.material.icons.filled.Download
import androidx.compose.material.icons.filled.Upload
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.linkdeck.plugins.ClipboardPlugin
import com.linkdeck.plugins.ClipboardResult
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.PacketType
import com.linkdeck.protocol.PairedDevice
import com.linkdeck.service.LinkDeckService
import kotlinx.coroutines.launch
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

private fun unavailableReason(device: PairedDevice?, peer: DeviceConnection?): String? = when {
    device == null -> "Pair this PC first"
    device.connectionPaused -> "Paused — resume in Privacy"
    "clipboard" !in device.sendPlugins -> "Sending disabled in Privacy"
    peer == null -> "Offline — waiting for connection"
    !peer.allows(PacketType.CLIPBOARD_CONTENT, true) -> "Waiting for authorization"
    else -> null
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun ClipboardTargetScreen(
    service: LinkDeckService?,
    plugin: ClipboardPlugin?,
    sharedText: String?,
    onFinished: () -> Unit
) {
    val context = LocalContext.current
    BackHandler(onBack = onFinished)
    Scaffold(topBar = {
        TopAppBar(
            title = { Text(if (sharedText == null) "Send clipboard text" else "Send shared text") },
            navigationIcon = {
                IconButton(onClick = onFinished) {
                    Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Cancel")
                }
            }
        )
    }) { padding ->
        Column(Modifier.padding(padding).padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            if (service == null || plugin == null) {
                Text("Starting LinkDeck…")
                return@Column
            }
            val devices by service.pairingManager.pairedDevices.collectAsState()
            val connections by service.connectionManager.activeConnections.collectAsState()
            Text(if (devices.isEmpty()) "Pair a PC to send text." else "Choose one PC to send to.")
            LazyColumn(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                items(devices, key = { it.deviceId }) { device ->
                    val peer = connections[device.deviceId]
                    val reason = unavailableReason(device, peer)
                    OutlinedButton(
                        modifier = Modifier.fillMaxWidth(),
                        enabled = reason == null,
                        onClick = {
                            val result = plugin.sendTo(device.deviceId, peer, sharedText)
                            Toast.makeText(context, result.message, Toast.LENGTH_SHORT).show()
                            if (result == ClipboardResult.QUEUED) onFinished()
                        }
                    ) {
                        Column(Modifier.weight(1f)) {
                            Text(device.deviceName)
                            Text(device.deviceId, style = MaterialTheme.typography.bodySmall)
                            if (reason != null) Text(reason, style = MaterialTheme.typography.bodySmall)
                        }
                        if (reason == null) Icon(Icons.Default.Upload, contentDescription = "Send")
                    }
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ClipboardScreen(
    service: LinkDeckService?,
    deviceId: String,
    onBack: () -> Unit
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val ready by service?.isReadyFlow?.collectAsState() ?: remember { mutableStateOf(false) }
    if (service == null || !ready) {
        Text("Starting LinkDeck…", modifier = Modifier.padding(32.dp))
        return
    }
    val devices by service.pairingManager.pairedDevices.collectAsState()
    val connections by service.connectionManager.activeConnections.collectAsState()
    val device = devices.find { it.deviceId == deviceId }
    val peer = connections[deviceId]
    val reason = unavailableReason(device, peer)
    val clipPlugin = remember(service) { service.pluginManager.getPlugin("clipboard") as? ClipboardPlugin }
    fun send(text: String? = null) {
        val result = clipPlugin?.sendTo(deviceId, peer, text) ?: ClipboardResult.FAILED
        Toast.makeText(context, result.message, Toast.LENGTH_SHORT).show()
    }
    var imageTarget by remember(deviceId, peer) { mutableStateOf<DeviceConnection?>(null) }
    val pickImage = rememberLauncherForActivityResult(ActivityResultContracts.GetContent()) { uri ->
        val target = imageTarget
        imageTarget = null
        if (uri != null && target != null && clipPlugin != null) scope.launch {
            val message = clipPlugin.sendImage(target, uri)
            Toast.makeText(context, message, Toast.LENGTH_LONG).show()
        }
    }
    val store = clipPlugin?.history
    val revision = store?.revision?.collectAsState()?.value
    val history = remember(store, deviceId, device?.certFingerprint, revision) {
        if (device == null || store == null) emptyList() else store.read(deviceId, device.certFingerprint)
    }
    fun stillAvailable(item: com.linkdeck.plugins.AndroidClipboardItem) =
        device != null && store?.read(deviceId, device.certFingerprint)?.any { it === item } == true
    val autoSync by service.preferences.autoClipboardFlow.collectAsState(initial = false)

    val timeFormat = remember { SimpleDateFormat("HH:mm:ss", Locale.getDefault()) }

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text("Clipboard Sync") },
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
                .padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(device?.deviceName ?: deviceId, style = MaterialTheme.typography.titleMedium,
                    modifier = Modifier.weight(1f), maxLines = 1, overflow = TextOverflow.Ellipsis)
                TextButton(enabled = reason == null, onClick = {
                    imageTarget = peer
                    pickImage.launch("image/png")
                }) { Text("Copy PNG to PC") }
            }
            if (reason != null) Text(reason)
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(10.dp)
            ) {
                Button(
                    enabled = reason == null,
                    onClick = { send() },
                    modifier = Modifier.weight(1f)
                ) {
                    Icon(Icons.Default.Upload, null)
                    Spacer(Modifier.width(6.dp))
                    Text("Send to PC")
                }

                OutlinedButton(
                    onClick = {
                        val queued = clipPlugin?.requestPcClipboard(peer) == true
                        Toast.makeText(context, if (queued) "Request queued" else "PC unavailable or access denied", Toast.LENGTH_SHORT).show()
                    },
                    modifier = Modifier.weight(1f)
                ) {
                    Icon(Icons.Default.Download, null)
                    Spacer(Modifier.width(6.dp))
                    Text("Get PC Clip")
                }
            }

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Column(modifier = Modifier.weight(1f)) {
                    Text("Auto-sync while LinkDeck is open", style = MaterialTheme.typography.titleSmall)
                    Text(
                        "Auto-sync sends to all permitted PCs while LinkDeck has focus. Use the notification or Quick Settings tile to choose one PC.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                }
                Switch(
                    checked = autoSync,
                    onCheckedChange = { enabled ->
                        scope.launch { service.preferences.setAutoClipboard(enabled) }
                    }
                )
            }

            HorizontalDivider()
            Row(verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text(device?.deviceName ?: "Clipboard history", style = MaterialTheme.typography.titleSmall,
                        fontWeight = FontWeight.Bold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text("Last 30 items · 1 hour", style = MaterialTheme.typography.bodySmall)
                }
                OutlinedButton(enabled = history.isNotEmpty(), onClick = {
                    if (device != null) store?.clear(deviceId, device.certFingerprint)
                }) { Text("Clear") }
            }

            if (history.isEmpty()) {
                Text(
                    "No clipboard items synced yet. Tap an item here once synced to re-send it to PC.",
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant
                )
            } else {
                LazyColumn(
                    verticalArrangement = Arrangement.spacedBy(8.dp),
                    modifier = Modifier.weight(1f)
                ) {
                    items(history) { item ->
                        Card(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clickable(enabled = reason == null) { if (stillAvailable(item)) send(item.text) }
                        ) {
                            Row(
                                modifier = Modifier.padding(12.dp),
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Column(modifier = Modifier.weight(1f)) {
                                    Text(
                                        text = item.text,
                                        maxLines = 3,
                                        overflow = TextOverflow.Ellipsis,
                                        style = MaterialTheme.typography.bodyMedium
                                    )
                                    Spacer(Modifier.height(4.dp))
                                    Text(
                                        text = "${if (item.isFromPc) "From PC" else if (item.delivered) "Copied on PC" else "Queued · unconfirmed"} • ${timeFormat.format(Date(item.timestamp))}",
                                        style = MaterialTheme.typography.labelSmall,
                                        color = MaterialTheme.colorScheme.onSurfaceVariant
                                    )
                                }
                                IconButton(onClick = {
                                    val copied = stillAvailable(item) && clipPlugin?.copyLocally(item) == true
                                    Toast.makeText(context, if (copied) "Copied locally" else "Copy unavailable", Toast.LENGTH_SHORT).show()
                                }) {
                                    Icon(Icons.Default.ContentCopy, contentDescription = "Copy")
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}
