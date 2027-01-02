package com.linkdeck.ui.screens

import androidx.compose.foundation.Image
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.linkdeck.plugins.MediaPlugin
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.PacketType
import com.linkdeck.protocol.PairedDevice
import com.linkdeck.service.LinkDeckService
import com.linkdeck.ui.components.DeviceCard

internal data class HomeAction(val title: String, val icon: ImageVector, val run: () -> Unit)

@Composable
internal fun ConnectedHome(
    modifier: Modifier,
    service: LinkDeckService,
    connection: DeviceConnection,
    device: PairedDevice,
    onDevices: () -> Unit,
    onPrivacy: () -> Unit,
    onPing: () -> Unit,
    actions: List<HomeAction>,
    onMedia: () -> Unit
) {
    val colors = MaterialTheme.colorScheme
    val typography = MaterialTheme.typography
    val media = remember(service) { service.pluginManager.getPlugin("media") as? MediaPlugin }
    BoxWithConstraints(modifier.fillMaxSize().padding(horizontal = 16.dp)) {
        val density = LocalDensity.current
        val fontScale = density.fontScale.coerceAtLeast(1f)
        val minWidth = 62.dp + 98.dp * fontScale
        val columns = ((maxWidth + 8.dp) / (minWidth + 8.dp)).toInt().coerceAtLeast(1)
        // In short landscape windows a fixed player could crowd out the controls.
        val pinPlayer = maxHeight >= 420.dp * fontScale
        val player = media?.takeIf { connection.allows(PacketType.MEDIA_STATE, false) }
        val rows = actions.chunked(columns)
        var viewportPx by remember { mutableIntStateOf(0) }
        var headerPx by remember { mutableIntStateOf(0) }
        // Account for the actual player, device card and scaled heading before growing tiles.
        val rowHeight = with(density) {
            val free = (viewportPx - headerPx).toDp() - 32.dp - 12.dp - 8.dp * (rows.size - 1)
            (free / rows.size.coerceAtLeast(1)).coerceIn(52.dp, 76.dp)
        }
        Column(Modifier.fillMaxSize()) {
            Column(
                Modifier.weight(1f).onSizeChanged { viewportPx = it.height }.verticalScroll(rememberScrollState()).padding(vertical = 16.dp),
                verticalArrangement = Arrangement.spacedBy(12.dp)
            ) {
                Column(Modifier.onSizeChanged { headerPx = it.height }, verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    Card(colors = CardDefaults.cardColors(containerColor = colors.primaryContainer.copy(alpha = .45f))) {
                        Column(Modifier.padding(12.dp)) {
                            DeviceCard(
                                name = device.deviceName,
                                address = connection.socket.inetAddress?.hostAddress ?: "LAN",
                                isConnected = true, status = "Connected", onClick = onDevices
                            )
                            Row(Modifier.fillMaxWidth().padding(top = 4.dp).horizontalScroll(rememberScrollState()),
                                verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                TextButton(onClick = onDevices) {
                                    Icon(Icons.Default.Devices, null, Modifier.size(18.dp))
                                    Spacer(Modifier.width(6.dp))
                                    Text("Devices")
                                }
                                TextButton(onClick = onPing) { Text("Ping") }
                                TextButton(onClick = onPrivacy) { Text("Privacy") }
                            }
                        }
                    }
                    Text("Controls", style = typography.titleMedium, fontWeight = FontWeight.Bold)
                }
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    rows.forEach { row ->
                        Row(Modifier.fillMaxWidth().heightIn(min = rowHeight).height(IntrinsicSize.Min),
                            horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            row.forEach { action ->
                                Card(onClick = action.run, modifier = Modifier.weight(1f).fillMaxHeight(),
                                    colors = CardDefaults.cardColors(containerColor = colors.secondaryContainer)) {
                                    Row(Modifier.fillMaxSize().padding(14.dp), verticalAlignment = Alignment.CenterVertically) {
                                        Icon(action.icon, null, tint = colors.onSecondaryContainer)
                                        Spacer(Modifier.width(10.dp))
                                        Text(action.title, style = typography.labelLarge, color = colors.onSecondaryContainer)
                                    }
                                }
                            }
                            repeat(columns - row.size) { Spacer(Modifier.weight(1f)) }
                        }
                    }
                }
                if (!pinPlayer && player != null) {
                    HomePlayer(player, connection, device.deviceId, onMedia)
                }
            }
            if (pinPlayer && player != null) {
                HomePlayer(player, connection, device.deviceId, onMedia, Modifier.padding(bottom = 12.dp))
            }
        }
    }
}

@Composable
private fun HomePlayer(media: MediaPlugin, peer: DeviceConnection, id: String, open: () -> Unit,
    modifier: Modifier = Modifier) {
    LaunchedEffect(peer) { media.requestState(id) }
    val sessions by media.sessions.collectAsState()
    val player = sessions[peer] ?: return
    if (player.title.isBlank() && player.appName.isBlank()) return
    val canControl = peer.allows(PacketType.MEDIA_COMMAND, true)
    Surface(modifier = modifier, shape = RoundedCornerShape(20.dp), color = MaterialTheme.colorScheme.surfaceContainer) {
        Row(Modifier.fillMaxWidth().padding(end = 6.dp), verticalAlignment = Alignment.CenterVertically) {
            Row(Modifier.weight(1f).clickable(onClickLabel = "Open media", onClick = open).padding(12.dp),
                verticalAlignment = Alignment.CenterVertically) {
                val art = player.albumArtBitmap
                if (art != null) Image(art.asImageBitmap(), null, Modifier.size(48.dp).clip(RoundedCornerShape(10.dp)),
                    contentScale = ContentScale.Crop)
                else Icon(Icons.Default.MusicNote, null, Modifier.size(32.dp))
                Spacer(Modifier.width(10.dp))
                Column {
                    Text(player.title.ifBlank { player.appName }, style = MaterialTheme.typography.titleSmall,
                        maxLines = 2, overflow = TextOverflow.Ellipsis)
                    val detail = player.artist.ifBlank { player.appName }
                    if (detail.isNotBlank() && player.title.isNotBlank()) Text(detail,
                        color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodySmall,
                        maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
            }
            IconButton({ media.togglePlayPause(id) }, enabled = canControl) {
                if (player.isPlaying) Icon(Icons.Default.Pause, "Pause") else Icon(Icons.Default.PlayArrow, "Play")
            }
            IconButton({ media.next(id) }, enabled = canControl) { Icon(Icons.Default.SkipNext, "Next track") }
        }
    }
}
