package com.linkdeck.ui.screens

import android.app.Activity
import android.content.Context
import android.content.Intent
import android.media.projection.MediaProjectionManager
import android.os.Build
import android.provider.Settings
import android.view.WindowManager
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import com.linkdeck.plugins.MirrorGeometry
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.PresentToAll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.runtime.derivedStateOf
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.platform.LocalContext
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.compose.ui.unit.dp
import com.linkdeck.plugins.ScreenShareStatus
import com.linkdeck.service.LinkDeckService

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ScreenShareScreen(service: LinkDeckService?, deviceId: String, onBack: () -> Unit) {
    if (service == null) return
    val context = LocalContext.current
    val plugin = remember(service) { service.screenSharePlugin }
    val owner by plugin.owner.collectAsState()
    if (owner != null && owner != deviceId) {
        Button(onClick = onBack) { Text("Another device is sharing. Go back") }
        return
    }
    val status by plugin.status.collectAsState()
    val message by plugin.statusMessage.collectAsState()
    // A new bitmap invalidates only the canvas. Rebuild input mapping on size changes.
    val latest = plugin.latestFrame.collectAsState()
    val frameSize by remember(latest) {
        derivedStateOf { latest.value?.let { IntSize(it.bitmap.width, it.bitmap.height) } }
    }
    val localInputAllowed by plugin.localInputAllowed.collectAsState()
    val frameRate by plugin.frameRate.collectAsState()
    val peerControl by plugin.peerControl.collectAsState()
    val audioState by plugin.audioState.collectAsState()
    var includeSound by remember(deviceId) { mutableStateOf(false) }
    var phoneSound by remember(deviceId) { mutableStateOf(false) }
    var soundDenied by remember(deviceId) { mutableStateOf(false) }
    var showTools by remember(status) { mutableStateOf(false) }
    var textToSend by remember { mutableStateOf("") }
    var showPermissionHelp by remember { mutableStateOf(false) }

    val captureLauncher = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        val data = result.data
        if (result.resultCode == Activity.RESULT_OK && data != null) {
            plugin.startPhoneScreen(deviceId, result.resultCode, data, phoneSound)
            phoneSound = false
        }
    }

    val soundPermission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        phoneSound = granted
        soundDenied = !granted
    }

    val viewingFullScreen = status == ScreenShareStatus.VIEWING_PC && frameSize != null
    val activity = context as? Activity
    DisposableEffect(activity, viewingFullScreen) {
        val window = activity?.window
        if (activity == null || window == null || !viewingFullScreen) {
            onDispose { }
        } else {
            val decorView = window.decorView
            val insetsController = WindowInsetsControllerCompat(window, decorView)
            val previousBarsVisible = ViewCompat.getRootWindowInsets(decorView)
                ?.isVisible(WindowInsetsCompat.Type.systemBars()) ?: true
            val previousBarsBehavior = insetsController.systemBarsBehavior
            val keepScreenOnWasSet = window.attributes.flags and WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON != 0
            val previousCutoutMode = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                window.attributes.layoutInDisplayCutoutMode
            } else {
                WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_DEFAULT
            }

            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                window.attributes = window.attributes.apply {
                    layoutInDisplayCutoutMode = WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES
                }
            }
            window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
            insetsController.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            insetsController.hide(WindowInsetsCompat.Type.systemBars())

            onDispose {
                insetsController.systemBarsBehavior = previousBarsBehavior
                if (previousBarsVisible) insetsController.show(WindowInsetsCompat.Type.systemBars())
                if (!keepScreenOnWasSet) window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                    window.attributes = window.attributes.apply {
                        layoutInDisplayCutoutMode = previousCutoutMode
                    }
                }
            }
        }
    }

    BackHandler(enabled = viewingFullScreen) {
        plugin.stopShare()
        onBack()
    }

    if (viewingFullScreen) {
        val dimensions = checkNotNull(frameSize)
        Box(Modifier.fillMaxSize().background(Color.Black), contentAlignment = Alignment.Center) {
            Canvas(
                contentDescription = "Remote PC screen",
                modifier = Modifier.fillMaxSize().pointerInput(plugin, deviceId, localInputAllowed, peerControl, dimensions.width, dimensions.height) {
                    if (!localInputAllowed || !peerControl) return@pointerInput
                    fun map(p: Offset, dragging: Boolean) = MirrorGeometry.normalize(
                        p.x, p.y, size.width, size.height, dimensions.width, dimensions.height, dragging)
                    awaitEachGesture {
                        val down = awaitFirstDown()
                        val first = map(down.position, false) ?: return@awaitEachGesture
                        down.consume()
                        val streaming = plugin.beginPointer(first, dimensions.width, dimensions.height)
                        val viewport = size
                        val slop = viewConfiguration.touchSlop * .5f
                        var dragging = false
                        val points = mutableListOf(first)
                        var finished = false
                        try {
                            while (true) {
                                val event = awaitPointerEvent()
                                if (event.changes.size != 1 || size != viewport) break
                                val change = event.changes.first()
                                if (change.id != down.id || change.isConsumed) break
                                if ((change.position - down.position).getDistance() > slop) dragging = true
                                val point = if (dragging) map(change.position, true) ?: break else first
                                change.consume()
                                if (!streaming && point != points.last()) {
                                    if (points.size >= 512) {
                                        val sampled = MirrorGeometry.sample(points)
                                        points.clear()
                                        points.addAll(sampled)
                                    }
                                    points.add(point)
                                }
                                if (!change.pressed) {
                                    if (streaming) plugin.endPointer(point) else plugin.sendGesture(points)
                                    finished = true
                                    break
                                }
                                if (streaming) plugin.movePointer(point)
                            }
                        } finally { if (streaming && !finished) plugin.endPointer(null) }
                    }
                }
            ) {
                val bitmap = latest.value?.bitmap ?: return@Canvas
                val bounds = MirrorGeometry.fit(size.width.toInt(), size.height.toInt(), bitmap.width, bitmap.height)
                    ?: return@Canvas
                drawImage(bitmap.asImageBitmap(), dstOffset = IntOffset(bounds.left, bounds.top),
                    dstSize = IntSize(bounds.width, bounds.height))
            }
            Button(onClick = { showTools = true }, modifier = Modifier.align(Alignment.TopEnd).padding(12.dp)) {
                Text(if (localInputAllowed) "Touch on" else "Controls")
            }
        }
        if (showTools) {
            AlertDialog(
                onDismissRequest = { showTools = false },
                title = { Text("PC screen") },
                text = {
                    Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Text("${dimensions.width} × ${dimensions.height} · $frameRate decoded fps")
                        ShareAudioControls(service, deviceId, false, audioState)
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Text("Touch and keyboard", Modifier.weight(1f))
                            Switch(localInputAllowed, plugin::setLocalRemoteInputAllowed, enabled = peerControl)
                        }
                        if (!peerControl) Text("Allow phone control on the Windows sharing bar first.")
                        else if (message.startsWith("Enable Input")) Text(message)
                        if (localInputAllowed && peerControl) {
                            OutlinedTextField(value = textToSend, onValueChange = { textToSend = it },
                                label = { Text("Send text to PC") }, maxLines = 3)
                            Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                                Button(onClick = { plugin.sendText(textToSend); textToSend = "" },
                                    enabled = textToSend.isNotBlank()) { Text("Send") }
                                TextButton(onClick = { plugin.sendKey("enter") }) { Text("Enter") }
                                TextButton(onClick = { plugin.sendKey("escape") }) { Text("Esc") }
                            }
                        }
                    }
                },
                confirmButton = { Button(onClick = { showTools = false }) { Text("Done") } },
                dismissButton = { TextButton(onClick = { plugin.stopShare() }) { Text("Stop sharing") } }
            )
        }
        return
    }

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text("Screen Share") },
                navigationIcon = {
                    IconButton(onClick = onBack) {
                        Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Back")
                    }
                }
            )
        }
    ) { padding ->
        Column(
            modifier = Modifier.fillMaxSize().padding(padding).verticalScroll(rememberScrollState()).padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            Card(Modifier.fillMaxWidth()) {
                Row(
                    modifier = Modifier.fillMaxWidth().padding(14.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(10.dp)
                ) {
                    Icon(Icons.Default.PresentToAll, contentDescription = null)
                    Column {
                        Text(message, style = MaterialTheme.typography.titleSmall)
                        Text(
                            "Mirroring is encrypted over your paired LAN connection.",
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant
                        )
                    }
                }
            }

            if (status == ScreenShareStatus.IDLE || status == ScreenShareStatus.ERROR) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text("Play PC sound on this phone")
                        Text("Includes apps on the Windows output. Select speakers in Controls during the share.", style = MaterialTheme.typography.bodySmall)
                    }
                    Switch(includeSound, { includeSound = it })
                }
                if (Build.VERSION.SDK_INT >= 29) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Column(Modifier.weight(1f)) {
                            Text("Play phone sound on PC")
                            Text(if (soundDenied) "Recording permission denied. You can still share video."
                                else "Share supported app sound. Android requires recording permission. Your microphone stays off.",
                                style = MaterialTheme.typography.bodySmall)
                        }
                        Switch(phoneSound, { enabled ->
                            val permission = android.Manifest.permission.RECORD_AUDIO
                            if (enabled && context.checkSelfPermission(permission) != android.content.pm.PackageManager.PERMISSION_GRANTED)
                                soundPermission.launch(permission)
                            else {
                                phoneSound = enabled
                                soundDenied = false
                            }
                        })
                    }
                }
            }
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                Button(
                    modifier = Modifier.weight(1f),
                    enabled = status == ScreenShareStatus.IDLE || status == ScreenShareStatus.ERROR,
                    onClick = { plugin.requestPcScreen(deviceId, includeSound) }
                ) { Text("View PC screen") }
                OutlinedButton(
                    modifier = Modifier.weight(1f),
                    enabled = status == ScreenShareStatus.IDLE || status == ScreenShareStatus.ERROR,
                    onClick = {
                        val manager = context.getSystemService(Context.MEDIA_PROJECTION_SERVICE) as MediaProjectionManager
                        val intent = if (Build.VERSION.SDK_INT >= 34) {
                            manager.createScreenCaptureIntent(android.media.projection.MediaProjectionConfig.createConfigForDefaultDisplay())
                        } else manager.createScreenCaptureIntent()
                        captureLauncher.launch(intent)
                    }
                ) { Text("Share this phone") }
            }

            if (status != ScreenShareStatus.IDLE) {
                OutlinedButton(onClick = { plugin.stopShare() }, modifier = Modifier.fillMaxWidth()) {
                    Text("Stop screen sharing")
                }
            }

            if (status == ScreenShareStatus.SHARING_PHONE) {
                ShareAudioControls(service, deviceId, true, audioState)
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f).padding(end = 12.dp)) {
                        Text("Allow PC touch and drag")
                        Text(if (peerControl) "PC control is enabled in the viewer." else "Enable control in the Windows viewer too.",
                            style = MaterialTheme.typography.bodySmall)
                    }
                    Switch(localInputAllowed, plugin::setLocalRemoteInputAllowed)
                }

                OutlinedButton(onClick = { showPermissionHelp = true }, modifier = Modifier.fillMaxWidth()) {
                    Text("Set up touch control")
                }
            }
        }
    }

    if (showPermissionHelp) {
        AlertDialog(
            onDismissRequest = { showPermissionHelp = false },
            title = { Text("Enable remote input") },
            text = {
                Text("Enable LinkDeck Remote Input in Accessibility to tap and drag from Windows during an approved share.")
            },
            confirmButton = {
                TextButton(onClick = {
                    showPermissionHelp = false
                    context.startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS))
                }) { Text("Accessibility settings") }
            },
            dismissButton = {
                TextButton(onClick = { showPermissionHelp = false }) { Text("Cancel") }
            }
        )
    }
}
