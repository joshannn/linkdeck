package com.linkdeck.ui.screens

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.rememberScrollState
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.runtime.saveable.rememberSaveable
import android.widget.Toast
import androidx.compose.foundation.Image
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.NotificationsActive
import androidx.compose.material.icons.filled.BugReport
import androidx.compose.material.icons.filled.CameraAlt
import androidx.compose.material.icons.filled.Computer
import androidx.compose.material.icons.filled.ContentPaste
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material.icons.filled.DoNotDisturbOff
import androidx.compose.material.icons.filled.DoNotDisturbOn
import androidx.compose.material.icons.filled.Edit
import androidx.compose.material.icons.filled.FolderOpen
import androidx.compose.material.icons.filled.Mic
import androidx.compose.material.icons.filled.MicOff
import androidx.compose.material.icons.filled.MonitorHeart
import androidx.compose.material.icons.filled.Mouse
import androidx.compose.material.icons.filled.MusicNote
import androidx.compose.material.icons.filled.NetworkPing
import androidx.compose.material.icons.filled.PowerSettingsNew
import androidx.compose.material.icons.filled.PresentToAll
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.Terminal
import androidx.compose.material.icons.filled.UploadFile
import androidx.compose.material.icons.filled.Wifi
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.linkdeck.R
import androidx.compose.material.icons.filled.Equalizer
import com.linkdeck.plugins.VolumePlugin
import com.linkdeck.plugins.MicPlugin
import com.linkdeck.plugins.PingPlugin
import com.linkdeck.plugins.WolPlugin
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import com.linkdeck.protocol.PairedDevice
import com.linkdeck.service.LinkDeckService
import com.linkdeck.ui.components.DeviceCard
import com.linkdeck.util.NetworkUtil
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.launch
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun DeviceListScreen(
    service: LinkDeckService?,
    onNavigateToPairing: (deviceId: String, deviceName: String, code: String) -> Unit,
    onNavigateToMedia: (deviceId: String) -> Unit,
    onNavigateToControl: (deviceId: String) -> Unit,
    onNavigateToPresentation: (deviceId: String) -> Unit,
    onNavigateToPower: (deviceId: String) -> Unit,
    onNavigateToClipboard: (deviceId: String) -> Unit,
    onNavigateToFiles: (deviceId: String) -> Unit,
    onNavigateToFileBrowser: (deviceId: String) -> Unit,
    onNavigateToCommands: (deviceId: String) -> Unit,
    onNavigateToStatus: (deviceId: String) -> Unit,
    onNavigateToScreenshot: (deviceId: String) -> Unit,
    onNavigateToScreenShare: (deviceId: String) -> Unit,
    onNavigateToPluginSettings: (deviceId: String) -> Unit,
    onNavigateToSettings: () -> Unit,
    onNavigateToLogs: () -> Unit
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()

    val isReady by service?.isReadyFlow?.collectAsState() ?: remember { mutableStateOf(false) }

    var showManualIpDialog by remember { mutableStateOf(false) }
    var manualIpInput by remember { mutableStateOf("") }

    var showRenameDialog by remember { mutableStateOf<PairedDevice?>(null) }
    var renameInput by remember { mutableStateOf("") }

    var showUnpairConfirm by remember { mutableStateOf<PairedDevice?>(null) }
    var showWolDialog by remember { mutableStateOf<PairedDevice?>(null) }
    var wolMacInput by remember { mutableStateOf("") }

    if (service == null || !isReady) {
        Scaffold(
            topBar = { TopAppBar(title = { LinkDeckBrandTitle() }) }
        ) { padding ->
            Column(
                modifier = Modifier
                    .fillMaxSize()
                    .padding(padding),
                verticalArrangement = Arrangement.Center,
                horizontalAlignment = Alignment.CenterHorizontally
            ) {
                Text("Starting LinkDeck service...", style = MaterialTheme.typography.titleMedium)
            }
        }
        return
    }

    val pairedDevices by service.pairingManager.pairedDevices.collectAsState()
    val discoveredDevices by service.discoveryManager.discoveredDevices.collectAsState()
    val activeConnections by service.connectionManager.activeConnections.collectAsState()
    val activeTargetId by service.activeTargetDeviceIdFlow.collectAsState()
    val dndEnabled by service.preferences.dndModeFlow.collectAsState(initial = false)

    val micPlugin = remember(service) { service.pluginManager.getPlugin("mic") as? MicPlugin }
    val pingPlugin = remember(service) { service.pluginManager.getPlugin("ping") as? PingPlugin }
    val wolPlugin = remember(service) { service.pluginManager.getPlugin("wol") as? WolPlugin }

    LaunchedEffect(pingPlugin) {
        pingPlugin?.pingResultFlow?.collectLatest { res ->
            Toast.makeText(context, "Ping reply: ${res.roundTripTimeMs} ms", Toast.LENGTH_SHORT).show()
        }
    }

    val selectedDeviceId = activeTargetId?.takeIf { it in activeConnections } ?: activeConnections.keys.firstOrNull()
    val selectedPaired = pairedDevices.firstOrNull { it.deviceId == selectedDeviceId }
    val targetPc = selectedDeviceId?.let { activeConnections[it] }
    var showFindPc by remember(targetPc) { mutableStateOf(false) }
    if (showFindPc && targetPc != null) {
        fun ring(start: Boolean) {
            val type = if (start) PacketType.FIND_PHONE_RING else PacketType.FIND_PHONE_STOP
            val queued = targetPc.send(Packet(type = type, body = buildJsonObject { put("target", "pc") }))
            if (!queued || !start) showFindPc = false
            Toast.makeText(context, if (queued) "Request queued" else "PC offline or access denied", Toast.LENGTH_SHORT).show()
        }
        AlertDialog(
            onDismissRequest = { showFindPc = false },
            title = { Text("Find ${selectedPaired?.deviceName ?: "PC"}") },
            text = { Text("Play a sound for up to 30 seconds at the PC’s current volume.") },
            confirmButton = { TextButton(onClick = { ring(true) }) { Text("Ring PC") } },
            dismissButton = { TextButton(onClick = { ring(false) }) { Text("Stop ringing") } }
        )
    }

    val unpairedDiscovered = discoveredDevices.values.filter { disc ->
        pairedDevices.none { it.deviceId == disc.deviceId }
    }

    var managing by rememberSaveable { mutableStateOf(false) }
    val connected = selectedDeviceId != null && selectedPaired != null && targetPc != null
    val showDevices = managing || !connected
    BackHandler(enabled = managing && connected) { managing = false }

    Scaffold(topBar = {
        TopAppBar(
            title = { LinkDeckBrandTitle() },
            navigationIcon = {
                if (managing && connected) IconButton({ managing = false }) {
                    Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back to controls")
                }
            },
            actions = {
                IconButton(onClick = { scope.launch { service.preferences.setDndMode(!dndEnabled) } }) {
                    Icon(if (dndEnabled) Icons.Default.DoNotDisturbOn else Icons.Default.DoNotDisturbOff,
                        if (dndEnabled) "Turn off Do Not Disturb" else "Turn on Do Not Disturb",
                        tint = if (dndEnabled) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurface)
                }
                IconButton(onClick = onNavigateToLogs) {
                    Icon(Icons.Default.BugReport, "Logs")
                }
                IconButton(onClick = onNavigateToSettings) { Icon(Icons.Default.Settings, "Settings") }
            }
        )
    }) { padding ->
        if (!showDevices) {
            val id = selectedDeviceId
            val muted = micPlugin?.states?.collectAsState()?.value?.get(targetPc)
            val owner by service.screenSharePlugin.owner.collectAsState()
            val volume = remember(service) { service.pluginManager.getPlugin("volume") as? VolumePlugin }
            var mixer by remember(targetPc) { mutableStateOf(false) }
            if (mixer && volume != null) {
                val state = volume.byPeer.collectAsState().value[targetPc]
                if (state == null) {
                    LaunchedEffect(targetPc) {
                        volume.requestPcVolumeState(id)
                        kotlinx.coroutines.delay(4000)
                        if (volume.byPeer.value[targetPc] == null) {
                            mixer = false
                            Toast.makeText(context, "No volume response. Check Device privacy.", Toast.LENGTH_SHORT).show()
                        }
                    }
                    AlertDialog(onDismissRequest = { mixer = false }, title = { Text("Reading PC volume…") },
                        confirmButton = { TextButton({ mixer = false }) { Text("Cancel") } })
                } else PcVolumeMixer(volume, id, state) { mixer = false }
            }
            ConnectedHome(
                modifier = Modifier.padding(padding),
                service = service, connection = targetPc, device = selectedPaired,
                onDevices = { managing = true },
                onPrivacy = { onNavigateToPluginSettings(id) },
                onPing = { pingPlugin?.sendPing(id) },
                onMedia = { onNavigateToMedia(id) },
                actions = listOf(
                    HomeAction("Control", Icons.Default.Mouse) { onNavigateToControl(id) },
                    HomeAction("Media", Icons.Default.MusicNote) { onNavigateToMedia(id) },
                    HomeAction(if (owner == id) "Return to share" else "Screen Share",
                        Icons.Default.PresentToAll) { onNavigateToScreenShare(id) },
                    HomeAction("Volume mixer", Icons.Default.Equalizer) {
                        if (volume != null && targetPc.allows(PacketType.VOLUME_STATE, false) &&
                            targetPc.allows(PacketType.VOLUME_SET, true)) mixer = true
                        else Toast.makeText(context, "Check volume access in Device privacy", Toast.LENGTH_SHORT).show()
                    },
                    HomeAction("Clipboard", Icons.Default.ContentPaste) { onNavigateToClipboard(id) },
                    HomeAction("Send files", Icons.Default.UploadFile) { onNavigateToFiles(id) },
                    HomeAction("Browse PC", Icons.Default.FolderOpen) { onNavigateToFileBrowser(id) },
                    HomeAction("Screenshot", Icons.Default.CameraAlt) { onNavigateToScreenshot(id) },
                    HomeAction("Presentation", Icons.Default.PresentToAll) { onNavigateToPresentation(id) },
                    HomeAction("Commands", Icons.Default.Terminal) { onNavigateToCommands(id) },
                    HomeAction("PC status", Icons.Default.MonitorHeart) { onNavigateToStatus(id) },
                    HomeAction("Find PC", Icons.Default.NotificationsActive) { showFindPc = true },
                    HomeAction(when (muted) {
                        true -> "Unmute PC mic"
                        false -> "Mute PC mic"
                        null -> "Toggle PC mic"
                    }, if (muted == true) Icons.Default.MicOff else Icons.Default.Mic) {
                        if (micPlugin?.togglePcMic(id) != true)
                            Toast.makeText(context, "Check microphone access in Device privacy", Toast.LENGTH_SHORT).show()
                    },
                    HomeAction("Power", Icons.Default.PowerSettingsNew) { onNavigateToPower(id) }
                )
            )
            return@Scaffold
        }
        LazyColumn(
            modifier = Modifier.fillMaxSize().padding(padding),
            contentPadding = PaddingValues(16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            item {
                Text(if (pairedDevices.isEmpty()) "Connect your PC" else "Your devices",
                    style = MaterialTheme.typography.headlineSmall, fontWeight = FontWeight.SemiBold)
                Spacer(Modifier.height(8.dp))
                val localIp = remember { NetworkUtil.getLocalIpAddress() }
                val ssid = remember { NetworkUtil.getWifiSsid(context) }
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Icon(Icons.Default.Wifi, contentDescription = null, modifier = Modifier.size(18.dp))
                    Spacer(Modifier.width(8.dp))
                    Text(
                        text = "$ssid  ·  This phone  $localIp",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                }
            }

            item {
                OutlinedButton({ showManualIpDialog = true }, Modifier.fillMaxWidth()) {
                    Icon(Icons.Default.Add, null)
                    Spacer(Modifier.width(8.dp))
                    Text("Connect by IP")
                }
            }
            if (pairedDevices.isNotEmpty()) {
                item {
                    Text(
                        "Paired Devices",
                        style = MaterialTheme.typography.titleMedium,
                        fontWeight = FontWeight.Bold
                    )
                }

                items(pairedDevices, key = { it.deviceId }) { dev ->
                    val conn = activeConnections[dev.deviceId]
                    val online = conn != null
                    val disc = discoveredDevices[dev.deviceId]
                    val addressText = when {
                        dev.connectionPaused -> "Resume in Privacy"
                        online -> conn?.socket?.inetAddress?.hostAddress ?: "LAN"
                        disc != null -> "${disc.host}:${disc.port} • Discovered"
                        else -> "Check Wi-Fi or wake PC"
                    }
                    val isSelected = selectedDeviceId == dev.deviceId

                    Card(
                        modifier = Modifier.fillMaxWidth(),
                        colors = CardDefaults.cardColors(
                            containerColor = if (isSelected) {
                                MaterialTheme.colorScheme.primaryContainer.copy(alpha = 0.45f)
                            } else {
                                MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.4f)
                            }
                        )
                    ) {
                        Column(modifier = Modifier.padding(12.dp)) {
                            DeviceCard(
                                name = dev.deviceName,
                                address = addressText,
                                isConnected = online,
                                status = when {
                                    dev.connectionPaused -> "Paused"
                                    online && isSelected -> "Active"
                                    online -> "Switch"
                                    disc != null -> "Connect"
                                    else -> "Offline"
                                },
                                deviceType = "desktop",
                                onClick = {
                                    if (online && !dev.connectionPaused) {
                                        service.activeTargetDeviceId = dev.deviceId
                                        managing = false
                                    }
                                    if (dev.connectionPaused) {
                                        onNavigateToPluginSettings(dev.deviceId)
                                    } else if (!online && disc != null) {
                                        service.connectionManager.connectToDevice(
                                            disc.host, disc.port, dev.certFingerprint
                                        )
                                        Toast.makeText(context, "Connecting to ${dev.deviceName}...", Toast.LENGTH_SHORT).show()
                                    } else if (!online) {
                                        onNavigateToPluginSettings(dev.deviceId)
                                    }
                                }
                            )

                            Row(
                                modifier = Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(top = 8.dp),
                                horizontalArrangement = Arrangement.spacedBy(8.dp)
                            ) {
                                if (online) {
                                    OutlinedButton(
                                        onClick = { pingPlugin?.sendPing(dev.deviceId) },
                                        contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp)
                                    ) {
                                        Icon(Icons.Default.NetworkPing, null, Modifier.size(16.dp))
                                        Spacer(Modifier.width(4.dp))
                                        Text("Ping")
                                    }
                                } else if (!dev.connectionPaused) {
                                    OutlinedButton(
                                        onClick = {
                                            wolMacInput = dev.macAddress ?: ""
                                            showWolDialog = dev
                                        },
                                        contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp)
                                    ) {
                                        Icon(Icons.Default.PowerSettingsNew, null, Modifier.size(16.dp))
                                        Spacer(Modifier.width(4.dp))
                                        Text("Wake PC")
                                    }
                                }

                                TextButton(onClick = { onNavigateToPluginSettings(dev.deviceId) }) {
                                    Text("Privacy")
                                }
                                IconButton(onClick = {
                                    renameInput = dev.deviceName
                                    showRenameDialog = dev
                                }) {
                                    Icon(Icons.Default.Edit, contentDescription = "Rename")
                                }
                                IconButton(onClick = { showUnpairConfirm = dev }) {
                                    Icon(Icons.Default.Delete, contentDescription = "Unpair")
                                }
                            }
                        }
                    }
                }
            }

            item {
                HorizontalDivider(modifier = Modifier.padding(vertical = 4.dp))
                Text(
                    "Discovered Nearby",
                    style = MaterialTheme.typography.titleMedium,
                    fontWeight = FontWeight.Bold
                )
            }

            if (unpairedDiscovered.isEmpty()) {
                item {
                    Text(
                        "Open LinkDeck on the PC and connect both devices to the same Wi-Fi, or use Connect by IP.",
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                    )
                }
            } else {
                items(unpairedDiscovered, key = { it.deviceId }) { disc ->
                    DeviceCard(
                        status = "Pair",
                        name = disc.deviceName,
                        address = "${disc.host}:${disc.port}",
                        isConnected = false,
                        deviceType = disc.deviceType,
                        onClick = {
                            service.connectionManager.initiatePairing(
                                disc.host, disc.port, disc.deviceId.takeUnless { it == "manual-${disc.host}:${disc.port}" }
                            )
                            Toast.makeText(context, "Requesting pairing with ${disc.deviceName}...", Toast.LENGTH_SHORT).show()
                        }
                    )
                }
            }
        }
    }

    if (showManualIpDialog) {
        AlertDialog(
            onDismissRequest = { showManualIpDialog = false },
            title = { Text("Connect by IP Address") },
            text = {
                Column {
                    Text("Enter the local Wi-Fi IP address shown in LinkDeck on your PC:")
                    Spacer(Modifier.height(8.dp))
                    OutlinedTextField(
                        value = manualIpInput,
                        onValueChange = { manualIpInput = it },
                        label = { Text("e.g. 192.168.1.42") },
                        singleLine = true
                    )
                }
            },
            confirmButton = {
                Button(onClick = {
                    val host = manualIpInput.trim()
                    if (host.isNotEmpty()) {
                        service.discoveryManager.addManualDevice(host, Packet.TCP_PORT)
                        service.connectionManager.initiatePairing(host, Packet.TCP_PORT)
                        showManualIpDialog = false
                        manualIpInput = ""
                    }
                }) { Text("Connect & Pair") }
            },
            dismissButton = {
                TextButton(onClick = { showManualIpDialog = false }) { Text("Cancel") }
            }
        )
    }

    showRenameDialog?.let { dev ->
        AlertDialog(
            onDismissRequest = { showRenameDialog = null },
            title = { Text("Rename Device") },
            text = {
                OutlinedTextField(
                    value = renameInput,
                    onValueChange = { renameInput = it },
                    label = { Text("Device Name") },
                    singleLine = true
                )
            },
            confirmButton = {
                Button(onClick = {
                    service.pairingManager.renameDevice(dev.deviceId, renameInput)
                    showRenameDialog = null
                }) { Text("Save") }
            },
            dismissButton = {
                TextButton(onClick = { showRenameDialog = null }) { Text("Cancel") }
            }
        )
    }

    showUnpairConfirm?.let { dev ->
        AlertDialog(
            onDismissRequest = { showUnpairConfirm = null },
            title = { Text("Unpair ${dev.deviceName}?") },
            text = { Text("This device will no longer be trusted until you pair again.") },
            confirmButton = {
                Button(onClick = {
                    if (!service.connectionManager.unpairDevice(dev)) {
                        Toast.makeText(context, "Could not remove this pairing. Refresh and try again.", Toast.LENGTH_SHORT).show()
                    }
                    showUnpairConfirm = null
                }) { Text("Unpair") }
            },
            dismissButton = {
                TextButton(onClick = { showUnpairConfirm = null }) { Text("Cancel") }
            }
        )
    }

    showWolDialog?.let { dev ->
        AlertDialog(
            onDismissRequest = { showWolDialog = null },
            title = { Text("Wake-on-LAN (${dev.deviceName})") },
            text = {
                Column {
                    Text("Enter PC MAC address (e.g. AA:BB:CC:DD:EE:FF):")
                    Spacer(Modifier.height(8.dp))
                    OutlinedTextField(
                        value = wolMacInput,
                        onValueChange = { wolMacInput = it },
                        label = { Text("MAC Address") },
                        singleLine = true
                    )
                }
            },
            confirmButton = {
                Button(onClick = {
                    val mac = wolMacInput.trim()
                    if (mac.isNotEmpty()) {
                        scope.launch {
                            if (service.pairingManager.getPairedDevice(dev.deviceId)?.sendPlugins?.contains("wol") != true) {
                                Toast.makeText(context, "Wake-on-LAN sending is disabled", Toast.LENGTH_SHORT).show()
                                return@launch
                            }
                            if (!service.pairingManager.updateMacAddress(dev, mac)) {
                                Toast.makeText(context, "Could not update this device", Toast.LENGTH_SHORT).show()
                                return@launch
                            }
                            wolPlugin?.sendWakeOnLan(mac)
                            Toast.makeText(context, "WoL packet sent to $mac", Toast.LENGTH_SHORT).show()
                        }
                        showWolDialog = null
                    }
                }) { Text("Send Magic Packet") }
            },
            dismissButton = {
                TextButton(onClick = { showWolDialog = null }) { Text("Cancel") }
            }
        )
    }
}

@Composable
private fun LinkDeckBrandTitle() {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Image(
            painter = painterResource(id = R.drawable.linkdeck_mark),
            contentDescription = null,
            modifier = Modifier.size(32.dp)
        )
        Spacer(modifier = Modifier.width(10.dp))
        Text("LinkDeck")
    }
}
