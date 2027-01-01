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
import androidx.compose.foundation.Image
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.shape.RoundedCornerShape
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
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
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
    val frame by plugin.latestFrame.collectAsState()
    val localInputAllowed by plugin.localInputAllowed.collectAsState()
    var textToSend by remember { mutableStateOf("") }
    var showPermissionHelp by remember { mutableStateOf(false) }

    val captureLauncher = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        val data = result.data
        if (result.resultCode == Activity.RESULT_OK && data != null) {
            plugin.startPhoneScreen(deviceId, result.resultCode, data)
        }
    }

    val viewingFullScreen = status == ScreenShareStatus.VIEWING_PC && frame != null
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
        Box(
            modifier = Modifier.fillMaxSize().background(Color.Black),
            contentAlignment = Alignment.Center
        ) {
            Image(
                bitmap = frame!!.bitmap.asImageBitmap(),
                contentDescription = "Remote PC screen",
                contentScale = ContentScale.Fit,
                modifier = Modifier.fillMaxSize()
            )
        }
    } else {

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
            modifier = Modifier.fillMaxSize().padding(padding).padding(16.dp),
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

            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                Button(
                    modifier = Modifier.weight(1f),
                    enabled = status == ScreenShareStatus.IDLE || status == ScreenShareStatus.ERROR,
                    onClick = { plugin.requestPcScreen(deviceId) }
                ) { Text("View PC screen") }
                OutlinedButton(
                    modifier = Modifier.weight(1f),
                    enabled = status == ScreenShareStatus.IDLE || status == ScreenShareStatus.ERROR,
                    onClick = {
                        val manager = context.getSystemService(Context.MEDIA_PROJECTION_SERVICE) as MediaProjectionManager
                        captureLauncher.launch(manager.createScreenCaptureIntent())
                    }
                ) { Text("Share this phone") }
            }

            if (status != ScreenShareStatus.IDLE) {
                OutlinedButton(onClick = { plugin.stopShare() }, modifier = Modifier.fillMaxWidth()) {
                    Text("Stop screen sharing")
                }
            }

            if (frame != null) {
                val currentFrame = frame!!
                BoxWithConstraints(
                    modifier = Modifier.fillMaxWidth().heightIn(max = 420.dp)
                        .aspectRatio(currentFrame.bitmap.width.toFloat() / currentFrame.bitmap.height)
                        .clip(RoundedCornerShape(12.dp))
                ) {
                    val boxWidth = constraints.maxWidth.toFloat()
                    val boxHeight = constraints.maxHeight.toFloat()
                    val aspect = currentFrame.bitmap.width.toFloat() / currentFrame.bitmap.height
                    val renderedWidth = minOf(boxWidth, boxHeight * aspect)
                    val renderedHeight = renderedWidth / aspect
                    val left = (boxWidth - renderedWidth) / 2f
                    val top = (boxHeight - renderedHeight) / 2f
                    Image(
                        bitmap = currentFrame.bitmap.asImageBitmap(),
                        contentDescription = "Remote device screen",
                        contentScale = ContentScale.Fit,
                        modifier = Modifier.fillMaxSize().pointerInput(plugin, deviceId, localInputAllowed) {
                            if (localInputAllowed) {
                                awaitEachGesture {
                                    val down = awaitFirstDown(requireUnconsumed = false)
                                    val points = mutableListOf(normalize(down.position, left, top, renderedWidth, renderedHeight))
                                    var pressed = true
                                    while (pressed) {
                                        val event = awaitPointerEvent()
                                        val change = event.changes.firstOrNull() ?: break
                                        points.add(normalize(change.position, left, top, renderedWidth, renderedHeight))
                                        pressed = change.pressed
                                        change.consume()
                                    }
                                    plugin.sendGesture(points)
                                }
                            }
                        }
                    )
                }
            } else {
                Card(Modifier.fillMaxWidth().height(150.dp)) {
                    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                        Text("The remote screen will appear here after the other device approves.")
                    }
                }
            }

            if (status == ScreenShareStatus.VIEWING_PC || status == ScreenShareStatus.SHARING_PHONE) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween
                ) {
                    Column(Modifier.weight(1f).padding(end = 12.dp)) {
                        Text(
                            if (status == ScreenShareStatus.VIEWING_PC) "Allow this phone to control the PC" else "Allow the PC to control this phone",
                            style = MaterialTheme.typography.bodyMedium
                        )
                        Text("The other side must also enable remote input.", style = MaterialTheme.typography.bodySmall)
                    }
                    Switch(checked = localInputAllowed, onCheckedChange = plugin::setLocalRemoteInputAllowed)
                }

                OutlinedTextField(
                    value = textToSend,
                    onValueChange = { textToSend = it },
                    modifier = Modifier.fillMaxWidth(),
                    label = { Text("Text to send to the remote device") },
                    enabled = localInputAllowed,
                    minLines = 1,
                    maxLines = 3
                )
                Button(
                    onClick = { plugin.sendText(textToSend); textToSend = "" },
                    enabled = localInputAllowed && textToSend.isNotBlank(),
                    modifier = Modifier.fillMaxWidth()
                ) { Text("Send text") }

                Row(horizontalArrangement = Arrangement.spacedBy(6.dp), modifier = Modifier.fillMaxWidth()) {
                    listOf("Enter", "Tab", "Backspace", "Esc", "←", "→").forEach { label ->
                        OutlinedButton(
                            onClick = { plugin.sendKey(label.toRemoteKey()) },
                            enabled = localInputAllowed,
                            modifier = Modifier.weight(1f),
                            contentPadding = androidx.compose.foundation.layout.PaddingValues(horizontal = 4.dp, vertical = 8.dp)
                        ) { Text(label, maxLines = 1, style = MaterialTheme.typography.labelSmall) }
                    }
                }
            }

            if (status == ScreenShareStatus.SHARING_PHONE) {
                OutlinedButton(onClick = { showPermissionHelp = true }, modifier = Modifier.fillMaxWidth()) {
                    Text("Set up touch and keyboard control")
                }
            }
        }
    }
    }

    if (showPermissionHelp) {
        AlertDialog(
            onDismissRequest = { showPermissionHelp = false },
            title = { Text("Enable remote input") },
            text = {
                Text("For Windows to control this phone, enable LinkDeck Remote Input in Accessibility and select LinkDeck Remote Keyboard in system keyboard settings. You can disable either permission at any time.")
            },
            confirmButton = {
                TextButton(onClick = {
                    showPermissionHelp = false
                    context.startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS))
                }) { Text("Accessibility settings") }
            },
            dismissButton = {
                TextButton(onClick = {
                    showPermissionHelp = false
                    context.startActivity(Intent(Settings.ACTION_INPUT_METHOD_SETTINGS))
                }) { Text("Keyboard settings") }
            }
        )
    }
}

private fun normalize(position: Offset, left: Float, top: Float, width: Float, height: Float): Pair<Float, Float> =
    ((position.x - left) / width).coerceIn(0f, 1f) to ((position.y - top) / height).coerceIn(0f, 1f)

private fun String.toRemoteKey(): String = when (this) {
    "Esc" -> "escape"
    "←" -> "left"
    "→" -> "right"
    else -> lowercase()
}
