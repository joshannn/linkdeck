package com.linkdeck

import android.app.KeyguardManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.ServiceConnection
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.IBinder
import android.view.KeyEvent
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.core.content.ContextCompat
import androidx.navigation.NavType
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.currentBackStackEntryAsState
import androidx.navigation.compose.rememberNavController
import androidx.navigation.navArgument
import com.linkdeck.plugins.ClipboardPlugin
import com.linkdeck.plugins.FilePlugin
import com.linkdeck.plugins.FindPhonePlugin
import com.linkdeck.plugins.VolumePlugin
import com.linkdeck.protocol.PairingState
import com.linkdeck.service.LinkDeckService
import com.linkdeck.ui.navigation.Routes
import com.linkdeck.ui.screens.ClipboardScreen
import com.linkdeck.ui.screens.ClipboardTargetScreen
import com.linkdeck.ui.screens.CommandScreen
import com.linkdeck.ui.screens.DeviceListScreen
import com.linkdeck.ui.screens.FileBrowserScreen
import com.linkdeck.ui.screens.FileScreen
import com.linkdeck.ui.screens.FindPhoneRingingScreen
import com.linkdeck.ui.screens.KeyboardScreen
import com.linkdeck.ui.screens.LogViewerScreen
import com.linkdeck.ui.screens.MediaControlScreen
import com.linkdeck.ui.screens.PairingScreen
import com.linkdeck.ui.screens.PluginSettingsScreen
import com.linkdeck.ui.screens.PowerScreen
import com.linkdeck.ui.screens.PresentationScreen
import com.linkdeck.ui.screens.ScreenshotScreen
import com.linkdeck.ui.screens.ScreenShareScreen
import com.linkdeck.ui.screens.SettingsScreen
import com.linkdeck.ui.screens.StatusScreen
import com.linkdeck.ui.screens.TouchpadScreen
import com.linkdeck.ui.theme.LinkDeckTheme

class MainActivity : ComponentActivity() {

    private var boundService by mutableStateOf<LinkDeckService?>(null)
    private var isBound by mutableStateOf(false)
    private var currentRoute: String? = null
    private var pendingShareIntent: Intent? = null
    private var resumed by mutableStateOf(false)
    private var focused by mutableStateOf(false)
    private var clipboardSyncOnResumePending by mutableStateOf(false)
    private var explicitClipboardSendPending by mutableStateOf(false)
    private var sharedText by mutableStateOf<String?>(null)
    private var useHardwareVolumeKeys: Boolean = true

    private val serviceConnection = object : ServiceConnection {
        override fun onServiceConnected(name: ComponentName?, binder: IBinder?) {
            val localBinder = binder as? LinkDeckService.LocalBinder
            boundService = localBinder?.getService()
            isBound = true
        }

        override fun onServiceDisconnected(name: ComponentName?) {
            isBound = false
            boundService = null
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()

        val startIntent = Intent(this, LinkDeckService::class.java).apply {
            action = LinkDeckService.ACTION_START
        }
        ContextCompat.startForegroundService(this, startIntent)

        if (savedInstanceState == null || savedInstanceState.getBoolean("pendingClipboard")) {
            receiveIntent(intent)
        }

        setContent {
            LinkDeckTheme {
                val service = boundService
                val navController = rememberNavController()
                val backStackEntry by navController.currentBackStackEntryAsState()
                currentRoute = backStackEntry?.destination?.route

                val isReady by service?.isReadyFlow?.collectAsState() ?: remember { mutableStateOf(false) }

                val clipboard = remember(service, isReady) {
                    if (isReady) service?.pluginManager?.getPlugin("clipboard") as? ClipboardPlugin else null
                }
                val autoClipboard by service?.preferences?.autoClipboardFlow?.collectAsState(initial = false)
                    ?: remember { mutableStateOf(false) }

                DisposableEffect(clipboard, resumed, autoClipboard, explicitClipboardSendPending) {
                    val keyguard = getSystemService(KeyguardManager::class.java)
                    val access = {
                        resumed && hasWindowFocus() && isBound && boundService === service &&
                            !keyguard.isKeyguardLocked && !keyguard.isDeviceLocked
                    }
                    if (resumed) {
                        clipboard?.foreground = access
                        clipboard?.choosingTarget = explicitClipboardSendPending
                        clipboard?.autoSync = autoClipboard
                    }
                    onDispose {
                        if (clipboard?.foreground === access) {
                            clipboard.foreground = null
                            clipboard.autoSync = false
                        }
                    }
                }
                LaunchedEffect(clipboard, isBound, resumed, focused, autoClipboard, clipboardSyncOnResumePending) {
                    if (clipboard != null && isBound && resumed && focused && autoClipboard &&
                        clipboardSyncOnResumePending && !explicitClipboardSendPending) {
                        clipboardSyncOnResumePending = false
                        clipboard.handleLocalClipboardChanged()
                    }
                }
                LaunchedEffect(service, isReady) {
                    if (isReady) pendingShareIntent?.let {
                        pendingShareIntent = null
                        handleFileShare(it)
                    }
                }

                val prefVolumeKeys by service?.preferences?.volumeKeysControlPcFlow?.collectAsState(initial = true)
                    ?: remember { mutableStateOf(true) }
                useHardwareVolumeKeys = prefVolumeKeys

                val findPhonePlugin = remember(service, isReady) {
                    if (isReady) service?.pluginManager?.getPlugin("findphone") as? FindPhonePlugin else null
                }
                val isRinging by findPhonePlugin?.isRingingFlow?.collectAsState()
                    ?: remember { mutableStateOf(false) }

                val pairingState by if (isReady && service != null) {
                    service.pairingManager.pairingState.collectAsState()
                } else {
                    remember { mutableStateOf<PairingState>(PairingState.Idle) }
                }

                LaunchedEffect(pairingState, explicitClipboardSendPending, isRinging) {
                    if (explicitClipboardSendPending || isRinging) return@LaunchedEffect
                    when (val ps = pairingState) {
                        is PairingState.IncomingRequest -> {
                            navController.navigate(
                                Routes.pairing(ps.deviceId, Uri.encode(ps.deviceName), ps.code)
                            ) {
                                launchSingleTop = true
                            }
                        }
                        is PairingState.OutgoingRequest -> {
                            navController.navigate(
                                Routes.pairing(ps.deviceId, Uri.encode(ps.deviceName), ps.code)
                            ) {
                                launchSingleTop = true
                            }
                        }
                        else -> Unit
                    }
                }

                if (isRinging && findPhonePlugin != null) {
                    FindPhoneRingingScreen(onDismiss = { findPhonePlugin.stopRinging() })
                } else if (explicitClipboardSendPending) {
                    ClipboardTargetScreen(
                        service = service?.takeIf { isReady },
                        plugin = clipboard,
                        sharedText = sharedText,
                        onFinished = {
                            explicitClipboardSendPending = false
                            sharedText = null
                        }
                    )
                } else {
                    NavHost(navController = navController, startDestination = Routes.DEVICE_LIST) {
                        composable(Routes.DEVICE_LIST) {
                            DeviceListScreen(
                                service = service,
                                onNavigateToPairing = { id, name, code ->
                                    navController.navigate(Routes.pairing(id, Uri.encode(name), code))
                                },
                                onNavigateToMedia = { navController.navigate(Routes.media(it)) },
                                onNavigateToTouchpad = { navController.navigate(Routes.touchpad(it)) },
                                onNavigateToKeyboard = { navController.navigate(Routes.keyboard(it)) },
                                onNavigateToPresentation = { navController.navigate(Routes.presentation(it)) },
                                onNavigateToPower = { navController.navigate(Routes.power(it)) },
                                onNavigateToClipboard = { navController.navigate(Routes.clipboard(it)) },
                                onNavigateToFiles = { navController.navigate(Routes.files(it)) },
                                onNavigateToFileBrowser = { navController.navigate(Routes.fileBrowser(it)) },
                                onNavigateToCommands = { navController.navigate(Routes.commands(it)) },
                                onNavigateToStatus = { navController.navigate(Routes.status(it)) },
                                onNavigateToScreenshot = { navController.navigate(Routes.screenshot(it)) },
                                onNavigateToScreenShare = { navController.navigate(Routes.screenShare(it)) },
                                onNavigateToPluginSettings = { navController.navigate(Routes.pluginSettings(it)) },
                                onNavigateToSettings = { navController.navigate(Routes.SETTINGS) },
                                onNavigateToLogs = { navController.navigate(Routes.LOGS) }
                            )
                        }

                        composable(
                            route = Routes.PAIRING,
                            arguments = listOf(
                                navArgument("deviceId") { type = NavType.StringType },
                                navArgument("deviceName") { type = NavType.StringType },
                                navArgument("code") { type = NavType.StringType }
                            )
                        ) { entry ->
                            val devId = entry.arguments?.getString("deviceId") ?: ""
                            val devName = Uri.decode(entry.arguments?.getString("deviceName") ?: "PC")
                            val code = entry.arguments?.getString("code") ?: "000000"
                            PairingScreen(
                                service = service,
                                deviceId = devId,
                                deviceName = devName,
                                code = code,
                                onFinished = { navController.popBackStack() }
                            )
                        }

                        composable(Routes.MEDIA) { entry ->
                            val devId = entry.arguments?.getString("deviceId") ?: ""
                            MediaControlScreen(service = service, deviceId = devId, onBack = { navController.popBackStack() })
                        }

                        composable(Routes.TOUCHPAD) { entry ->
                            val devId = entry.arguments?.getString("deviceId") ?: ""
                            TouchpadScreen(
                                service = service,
                                deviceId = devId,
                                onBack = { navController.popBackStack() },
                                onOpenKeyboard = { navController.navigate(Routes.keyboard(devId)) },
                                onOpenPresentation = { navController.navigate(Routes.presentation(devId)) }
                            )
                        }

                        composable(Routes.KEYBOARD) { entry ->
                            val devId = entry.arguments?.getString("deviceId") ?: ""
                            KeyboardScreen(service = service, deviceId = devId, onBack = { navController.popBackStack() })
                        }

                        composable(Routes.PRESENTATION) { entry ->
                            val devId = entry.arguments?.getString("deviceId") ?: ""
                            PresentationScreen(service = service, deviceId = devId, onBack = { navController.popBackStack() })
                        }

                        composable(Routes.POWER) { entry ->
                            val devId = entry.arguments?.getString("deviceId") ?: ""
                            PowerScreen(service = service, deviceId = devId, onBack = { navController.popBackStack() })
                        }

                        composable(Routes.CLIPBOARD) { entry ->
                            val devId = entry.arguments?.getString("deviceId") ?: ""
                            ClipboardScreen(service = service, deviceId = devId, onBack = { navController.popBackStack() })
                        }

                        composable(Routes.FILES) { entry ->
                            val devId = entry.arguments?.getString("deviceId") ?: ""
                            FileScreen(
                                service = service,
                                deviceId = devId,
                                onBack = { navController.popBackStack() },
                                onOpenBrowsePc = { navController.navigate(Routes.fileBrowser(devId)) }
                            )
                        }

                        composable(Routes.FILE_BROWSER) { entry ->
                            val devId = entry.arguments?.getString("deviceId") ?: ""
                            FileBrowserScreen(service = service, deviceId = devId, onBack = { navController.popBackStack() })
                        }

                        composable(Routes.COMMANDS) { entry ->
                            val devId = entry.arguments?.getString("deviceId") ?: ""
                            CommandScreen(service = service, deviceId = devId, onBack = { navController.popBackStack() })
                        }

                        composable(Routes.STATUS) { entry ->
                            val devId = entry.arguments?.getString("deviceId") ?: ""
                            StatusScreen(service = service, deviceId = devId, onBack = { navController.popBackStack() })
                        }

                        composable(Routes.SCREENSHOT) { entry ->
                            val devId = entry.arguments?.getString("deviceId") ?: ""
                            ScreenshotScreen(service = service, deviceId = devId, onBack = { navController.popBackStack() })
                        }

                        composable(Routes.SCREEN_SHARE) { entry ->
                            val devId = entry.arguments?.getString("deviceId") ?: ""
                            ScreenShareScreen(service = service, deviceId = devId, onBack = { navController.popBackStack() })
                        }

                        composable(Routes.PLUGIN_SETTINGS) { entry ->
                            val devId = entry.arguments?.getString("deviceId") ?: ""
                            PluginSettingsScreen(service = service, deviceId = devId, onBack = { navController.popBackStack() })
                        }

                        composable(Routes.SETTINGS) {
                            SettingsScreen(service = service, onBack = { navController.popBackStack() })
                        }

                        composable(Routes.LOGS) {
                            LogViewerScreen(onBack = { navController.popBackStack() })
                        }
                    }
                }
            }
        }
    }

    override fun onStart() {
        super.onStart()
        val bindIntent = Intent(this, LinkDeckService::class.java)
        bindService(bindIntent, serviceConnection, Context.BIND_AUTO_CREATE)
    }

    override fun onStop() {
        super.onStop()
        if (isBound) {
            unbindService(serviceConnection)
            isBound = false
        }
    }

    override fun onResume() {
        super.onResume()
        resumed = true
        clipboardSyncOnResumePending = !explicitClipboardSendPending
    }

    override fun onPause() {
        resumed = false
        super.onPause()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        focused = hasFocus
    }

    override fun onSaveInstanceState(outState: Bundle) {
        outState.putBoolean("pendingClipboard", explicitClipboardSendPending)
        super.onSaveInstanceState(outState)
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        receiveIntent(intent)
    }

    private fun receiveIntent(intent: Intent) {
        pendingShareIntent = null
        sharedText = null
        explicitClipboardSendPending = false
        when {
            intent.action == LinkDeckService.ACTION_SEND_CLIPBOARD -> Unit
            intent.action == Intent.ACTION_SEND && !intent.hasExtra(Intent.EXTRA_STREAM) -> {
                sharedText = intent.getCharSequenceExtra(Intent.EXTRA_TEXT)?.toString()?.takeIf { it.isNotEmpty() }
                    ?: return
            }
            intent.action == Intent.ACTION_SEND || intent.action == Intent.ACTION_SEND_MULTIPLE -> {
                if (boundService?.isReadyFlow?.value == true) handleFileShare(intent)
                else pendingShareIntent = intent
                return
            }
            else -> return
        }
        clipboardSyncOnResumePending = false
        explicitClipboardSendPending = true
    }

    override fun onKeyDown(keyCode: Int, event: KeyEvent?): Boolean {
        val service = boundService
        if (currentRoute == Routes.MEDIA && service != null && service.isReadyFlow.value) {
            val devId = service.activeTargetDeviceId
            if (useHardwareVolumeKeys && devId != null) {
                val volPlugin = service.pluginManager.getPlugin("volume") as? VolumePlugin
                if (volPlugin != null) {
                    val cur = volPlugin.pcVolumeState.value.masterLevel
                    if (keyCode == KeyEvent.KEYCODE_VOLUME_UP) {
                        volPlugin.setMasterVolume(devId, (cur + 5).coerceAtMost(100))
                        return true
                    } else if (keyCode == KeyEvent.KEYCODE_VOLUME_DOWN) {
                        volPlugin.setMasterVolume(devId, (cur - 5).coerceAtLeast(0))
                        return true
                    }
                }
            }
        }
        return super.onKeyDown(keyCode, event)
    }

    private fun handleFileShare(intent: Intent) {
        val service = boundService ?: return
        val devId = service.activeTargetDeviceId ?: service.connectionManager.activeConnections.value.keys.firstOrNull()
        if (devId == null) {
            Toast.makeText(this, "No connected PC to share to", Toast.LENGTH_SHORT).show()
            return
        }

        val filePlugin = service.pluginManager.getPlugin("file") as? FilePlugin

        when (intent.action) {
            Intent.ACTION_SEND -> {
                val streamUri = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                    intent.getParcelableExtra(Intent.EXTRA_STREAM, Uri::class.java)
                } else {
                    @Suppress("DEPRECATION")
                    intent.getParcelableExtra(Intent.EXTRA_STREAM)
                }

                if (streamUri != null) {
                    filePlugin?.sendFileToPc(devId, streamUri)
                    Toast.makeText(this, "Sending shared file to PC...", Toast.LENGTH_SHORT).show()
                }
            }

            Intent.ACTION_SEND_MULTIPLE -> {
                val uris = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                    intent.getParcelableArrayListExtra(Intent.EXTRA_STREAM, Uri::class.java)
                } else {
                    @Suppress("DEPRECATION")
                    intent.getParcelableArrayListExtra(Intent.EXTRA_STREAM)
                }
                uris?.forEach { filePlugin?.sendFileToPc(devId, it) }
                if (!uris.isNullOrEmpty()) {
                    Toast.makeText(this, "Sending ${uris.size} shared files to PC...", Toast.LENGTH_SHORT).show()
                }
            }
        }
    }
}
