package com.linkdeck.ui.screens

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.ArrowDropDown
import androidx.compose.material.icons.filled.MusicNote
import androidx.compose.material.icons.filled.Pause
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Repeat
import androidx.compose.material.icons.filled.Shuffle
import androidx.compose.material.icons.filled.SkipNext
import androidx.compose.material.icons.filled.SkipPrevious
import androidx.compose.material.icons.filled.Speed
import androidx.compose.material.icons.filled.Stop
import androidx.compose.material.icons.filled.VolumeUp
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledIconButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.linkdeck.plugins.MediaPlugin
import com.linkdeck.plugins.PcMediaState
import com.linkdeck.plugins.PcVolumeState
import com.linkdeck.plugins.VolumePlugin
import com.linkdeck.service.LinkDeckService
import com.linkdeck.ui.components.GesturePlayerView
import com.linkdeck.ui.components.MediaSeekBar
import com.linkdeck.ui.components.VolumeSlider
import kotlinx.coroutines.delay

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun MediaControlScreen(
    service: LinkDeckService?,
    deviceId: String,
    onBack: () -> Unit
) {
    val mediaPlugin = remember(service) { service?.pluginManager?.getPlugin("media") as? MediaPlugin }
    val volumePlugin = remember(service) { service?.pluginManager?.getPlugin("volume") as? VolumePlugin }

    val mediaState by mediaPlugin?.pcMediaState?.collectAsState() ?: remember { mutableStateOf(PcMediaState()) }
    val volumeState by volumePlugin?.pcVolumeState?.collectAsState() ?: remember { mutableStateOf(PcVolumeState()) }

    var showPlayerMenu by remember { mutableStateOf(false) }
    var showSpeedMenu by remember { mutableStateOf(false) }
    var showVolumeMixer by remember { mutableStateOf(false) }
    var gestureBanner by remember { mutableStateOf<String?>(null) }
    var livePosMs by remember(mediaState.positionMs, mediaState.isPlaying) {
        mutableLongStateOf(mediaState.positionMs)
    }
    var volumeDragActive by remember { mutableStateOf(false) }
    var targetVolume by remember { mutableIntStateOf(volumeState.masterLevel) }
    var volumeInputSequence by remember { mutableIntStateOf(0) }

    LaunchedEffect(volumeState.masterLevel, volumeDragActive) {
        if (!volumeDragActive) targetVolume = volumeState.masterLevel
    }

    LaunchedEffect(volumeInputSequence) {
        if (volumeDragActive) {
            delay(450L)
            volumeDragActive = false
        }
    }

    LaunchedEffect(deviceId) {
        mediaPlugin?.requestState(deviceId)
        volumePlugin?.requestPcVolumeState(deviceId)
    }

    LaunchedEffect(mediaState.positionMs, mediaState.isPlaying) {
        livePosMs = mediaState.positionMs
        while (mediaState.isPlaying) {
            delay(1000L)
            livePosMs = (livePosMs + 1000L).coerceAtMost(mediaState.durationMs.coerceAtLeast(livePosMs + 1000L))
        }
    }

    LaunchedEffect(gestureBanner) {
        if (gestureBanner != null) {
            delay(1200L)
            gestureBanner = null
        }
    }

    Scaffold(
        topBar = {
            TopAppBar(
                title = {
                    Box {
                        TextButton(onClick = { showPlayerMenu = true }) {
                            val activeName = mediaState.players.firstOrNull { it.id == mediaState.activePlayerId }?.name
                                ?: mediaState.appName.ifEmpty { "PC Media" }
                            Text(activeName, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Icon(Icons.Default.ArrowDropDown, contentDescription = "Switch Player")
                        }
                        DropdownMenu(expanded = showPlayerMenu, onDismissRequest = { showPlayerMenu = false }) {
                            if (mediaState.players.isEmpty()) {
                                DropdownMenuItem(text = { Text("No media sources") }, onClick = { showPlayerMenu = false })
                            } else {
                                mediaState.players.forEach { player ->
                                    DropdownMenuItem(
                                        text = {
                                            Column {
                                                Text(
                                                    if (player.isActive) "${player.name} • Selected" else player.name,
                                                    maxLines = 1,
                                                    overflow = TextOverflow.Ellipsis
                                                )
                                                val track = listOf(player.title, player.artist)
                                                    .filter { it.isNotBlank() }
                                                    .joinToString(" — ")
                                                    .ifBlank { "No track metadata" }
                                                Text(
                                                    "$track · ${if (player.isPlaying) "Playing" else "Paused"}",
                                                    style = MaterialTheme.typography.bodySmall,
                                                    maxLines = 1,
                                                    overflow = TextOverflow.Ellipsis
                                                )
                                            }
                                        },
                                        onClick = {
                                            mediaPlugin?.selectPlayer(deviceId, player.id)
                                            showPlayerMenu = false
                                        }
                                    )
                                }
                            }
                        }
                    }
                },
                navigationIcon = {
                    IconButton(onClick = onBack) {
                        Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Back")
                    }
                },
                actions = {
                    IconButton(onClick = {
                        volumePlugin?.requestPcVolumeState(deviceId)
                        showVolumeMixer = true
                    }) {
                        Icon(Icons.Default.VolumeUp, contentDescription = "Volume Mixer")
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
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            GesturePlayerView(
                modifier = Modifier
                    .weight(1f)
                    .fillMaxWidth(),
                onSingleTap = {
                    mediaPlugin?.togglePlayPause(deviceId)
                    gestureBanner = if (mediaState.isPlaying) "Paused" else "Playing"
                },
                onDoubleTapLeft = {
                    mediaPlugin?.seekBy(deviceId, -10_000L)
                    gestureBanner = "-10s"
                },
                onDoubleTapRight = {
                    mediaPlugin?.seekBy(deviceId, 10_000L)
                    gestureBanner = "+10s"
                },
                onVolumeDrag = { deltaY ->
                    val step = (deltaY / 12f).toInt().coerceIn(-10, 10)
                    volumeDragActive = true
                    volumeInputSequence++
                    val newVol = (targetVolume + step).coerceIn(0, 100)
                    targetVolume = newVol
                    volumePlugin?.setMasterVolume(deviceId, newVol)
                    gestureBanner = "Volume: $newVol%"
                },
                onLongPress = {
                    val newMute = !volumeState.masterMuted
                    volumePlugin?.setMasterVolume(deviceId, targetVolume, newMute)
                    gestureBanner = if (newMute) "Muted" else "Unmuted"
                }
            ) {
                Column(
                    modifier = Modifier.fillMaxSize(),
                    verticalArrangement = Arrangement.Center,
                    horizontalAlignment = Alignment.CenterHorizontally
                ) {
                    Box(
                        modifier = Modifier
                            .fillMaxWidth(0.72f)
                            .aspectRatio(1f)
                            .clip(RoundedCornerShape(16.dp))
                            .background(MaterialTheme.colorScheme.surfaceVariant),
                        contentAlignment = Alignment.Center
                    ) {
                        val bmp = mediaState.albumArtBitmap
                        if (bmp != null) {
                            Image(
                                bitmap = bmp.asImageBitmap(),
                                contentDescription = "Album Art",
                                modifier = Modifier.fillMaxSize(),
                                contentScale = ContentScale.Crop
                            )
                        } else {
                            Icon(
                                imageVector = Icons.Default.MusicNote,
                                contentDescription = null,
                                modifier = Modifier.size(72.dp),
                                tint = MaterialTheme.colorScheme.onSurfaceVariant
                            )
                        }

                        if (gestureBanner != null) {
                            Box(
                                modifier = Modifier
                                    .align(Alignment.BottomCenter)
                                    .padding(12.dp)
                                    .clip(RoundedCornerShape(10.dp))
                                    .background(MaterialTheme.colorScheme.surface.copy(alpha = 0.88f))
                                    .padding(horizontal = 14.dp, vertical = 6.dp)
                            ) {
                                Text(
                                    text = gestureBanner!!,
                                    style = MaterialTheme.typography.labelLarge,
                                    fontWeight = FontWeight.Bold
                                )
                            }
                        }
                    }

                    Spacer(Modifier.height(16.dp))

                    Text(
                        text = mediaState.title.ifEmpty { "Nothing Playing on PC" },
                        style = MaterialTheme.typography.titleLarge,
                        fontWeight = FontWeight.Bold,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis,
                        textAlign = TextAlign.Center
                    )

                    if (mediaState.artist.isNotEmpty() || mediaState.album.isNotEmpty()) {
                        Spacer(Modifier.height(4.dp))
                        Text(
                            text = listOf(mediaState.artist, mediaState.album).filter { it.isNotEmpty() }.joinToString(" — "),
                            style = MaterialTheme.typography.bodyMedium,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis
                        )
                    }

                    Spacer(Modifier.height(6.dp))
                    Text(
                        text = "Tap: Play/Pause • Double-Tap L/R: Prev/Next • Swipe: Volume • Hold: Mute",
                        style = MaterialTheme.typography.labelSmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        textAlign = TextAlign.Center
                    )
                }
            }

            MediaSeekBar(
                positionMs = livePosMs,
                durationMs = mediaState.durationMs,
                onSeek = { targetMs ->
                    livePosMs = targetMs
                    mediaPlugin?.seek(deviceId, targetMs)
                }
            )

            Spacer(Modifier.height(8.dp))

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceEvenly,
                verticalAlignment = Alignment.CenterVertically
            ) {
                IconButton(onClick = {
                    mediaPlugin?.setShuffle(deviceId, !(mediaState.shuffle ?: false))
                }) {
                    Icon(
                        Icons.Default.Shuffle,
                        contentDescription = "Shuffle",
                        tint = if (mediaState.shuffle == true) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant
                    )
                }

                IconButton(onClick = { mediaPlugin?.previous(deviceId) }) {
                    Icon(Icons.Default.SkipPrevious, contentDescription = "Previous", modifier = Modifier.size(32.dp))
                }

                FilledIconButton(
                    onClick = { mediaPlugin?.togglePlayPause(deviceId) },
                    modifier = Modifier.size(56.dp)
                ) {
                    Icon(
                        imageVector = if (mediaState.isPlaying) Icons.Default.Pause else Icons.Default.PlayArrow,
                        contentDescription = if (mediaState.isPlaying) "Pause" else "Play",
                        modifier = Modifier.size(32.dp)
                    )
                }

                IconButton(onClick = { mediaPlugin?.next(deviceId) }) {
                    Icon(Icons.Default.SkipNext, contentDescription = "Next", modifier = Modifier.size(32.dp))
                }

                IconButton(onClick = {
                    val nextMode = when (mediaState.repeat?.lowercase()) {
                        "none", null -> "list"
                        "list" -> "track"
                        else -> "none"
                    }
                    mediaPlugin?.setRepeat(deviceId, nextMode)
                }) {
                    Icon(
                        Icons.Default.Repeat,
                        contentDescription = "Repeat",
                        tint = if (mediaState.repeat != null && mediaState.repeat != "none") {
                            MaterialTheme.colorScheme.primary
                        } else {
                            MaterialTheme.colorScheme.onSurfaceVariant
                        }
                    )
                }
            }

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                IconButton(onClick = { mediaPlugin?.stop(deviceId) }) {
                    Icon(Icons.Default.Stop, contentDescription = "Stop")
                }

                Box {
                    OutlinedButton(onClick = { showSpeedMenu = true }) {
                        Icon(Icons.Default.Speed, null, Modifier.size(16.dp))
                        Spacer(Modifier.width(4.dp))
                        Text("${mediaState.playbackSpeed}x")
                    }
                    DropdownMenu(expanded = showSpeedMenu, onDismissRequest = { showSpeedMenu = false }) {
                        listOf(0.5, 0.75, 1.0, 1.25, 1.5, 2.0).forEach { spd ->
                            DropdownMenuItem(
                                text = { Text("${spd}x") },
                                onClick = {
                                    mediaPlugin?.setPlaybackSpeed(deviceId, spd)
                                    showSpeedMenu = false
                                }
                            )
                        }
                    }
                }
            }
        }
    }

    if (showVolumeMixer) {
        AlertDialog(
            onDismissRequest = { showVolumeMixer = false },
            title = { Text("PC Volume Mixer") },
            text = {
                Column(modifier = Modifier.verticalScroll(rememberScrollState())) {
                    Text("Master Volume", style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.Bold)
                    VolumeSlider(
                        label = "Master",
                        level = volumeState.masterLevel,
                        isMuted = volumeState.masterMuted,
                        onLevelChange = { volumePlugin?.setMasterVolume(deviceId, it) },
                        onMuteToggle = {
                            volumePlugin?.setMasterVolume(deviceId, volumeState.masterLevel, !volumeState.masterMuted)
                        }
                    )

                    HorizontalDivider(Modifier.padding(vertical = 8.dp))
                    Text("Output Device", style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.Bold)
                    Spacer(Modifier.height(4.dp))
                    if (volumeState.outputDevices.isEmpty()) {
                        Text("No active output devices found", style = MaterialTheme.typography.bodySmall)
                    } else {
                        volumeState.outputDevices.forEach { out ->
                            TextButton(
                                onClick = { volumePlugin?.setOutputDevice(deviceId, out.deviceId) }
                            ) {
                                Text(if (out.isDefault) "● ${out.name}" else out.name)
                            }
                        }
                    }

                    if (volumeState.appSessions.isNotEmpty()) {
                        HorizontalDivider(Modifier.padding(vertical = 8.dp))
                        Text("Applications", style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.Bold)
                        volumeState.appSessions.forEach { app ->
                            Spacer(Modifier.height(4.dp))
                            Text(app.name, style = MaterialTheme.typography.labelMedium)
                            VolumeSlider(
                                label = app.name,
                                level = app.level,
                                isMuted = app.muted,
                                onLevelChange = { volumePlugin?.setAppVolume(deviceId, app.pid, it) },
                                onMuteToggle = { volumePlugin?.setAppVolume(deviceId, app.pid, app.level, !app.muted) }
                            )
                        }
                    }
                }
            },
            confirmButton = {
                Button(onClick = { showVolumeMixer = false }) { Text("Close") }
            }
        )
    }
}
