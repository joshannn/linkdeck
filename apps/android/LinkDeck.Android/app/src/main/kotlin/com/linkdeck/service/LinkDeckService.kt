package com.linkdeck.service

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ServiceInfo
import android.net.wifi.WifiManager
import android.os.Binder
import android.os.Build
import android.os.IBinder
import android.os.PowerManager
import android.telephony.TelephonyManager
import androidx.core.app.NotificationCompat
import com.linkdeck.MainActivity
import com.linkdeck.R
import com.linkdeck.receiver.CallStateReceiver
import com.linkdeck.widget.MediaControlWidgetUpdater
import com.linkdeck.plugins.PcMediaState
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import com.linkdeck.plugins.ClipboardPlugin
import com.linkdeck.plugins.CommandPlugin
import com.linkdeck.plugins.FilePlugin
import com.linkdeck.plugins.FindPhonePlugin
import com.linkdeck.plugins.InputPlugin
import com.linkdeck.plugins.LockPlugin
import com.linkdeck.plugins.MediaPlugin
import com.linkdeck.plugins.MicPlugin
import com.linkdeck.plugins.NotificationMirrorPlugin
import com.linkdeck.plugins.PhonePlugin
import com.linkdeck.plugins.PingPlugin
import com.linkdeck.plugins.PluginManager
import com.linkdeck.plugins.PowerPlugin
import com.linkdeck.plugins.ScreenshotPlugin
import com.linkdeck.plugins.ScreenSharePlugin
import com.linkdeck.plugins.StatusPlugin
import com.linkdeck.plugins.VolumePlugin
import com.linkdeck.plugins.WolPlugin
import com.linkdeck.protocol.CertificateManager
import com.linkdeck.protocol.ConnectionManager
import com.linkdeck.protocol.DiscoveryManager
import com.linkdeck.protocol.FileTransferManager
import com.linkdeck.protocol.PairingManager
import com.linkdeck.protocol.TlsSocketFactory
import com.linkdeck.util.AppPreferences
import com.linkdeck.util.Logger
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File

/**
 * Central foreground service maintaining the TLS connection, discovery,
 * and all 16 background plugins.
 */
class LinkDeckService : Service() {

    companion object {
        const val CHANNEL_ID = "linkdeck_service_channel"
        const val NOTIFICATION_ID = 1001

        const val ACTION_START = "com.linkdeck.action.START"
        const val ACTION_STOP = "com.linkdeck.action.STOP"
        const val ACTION_SEND_CLIPBOARD = "com.linkdeck.action.SEND_CLIPBOARD"

        // System callbacks can run before the foreground service finishes starting.
        @Volatile var instance: LinkDeckService? = null
            private set
    }

    private val serviceScope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private val binder = LocalBinder()

    lateinit var preferences: AppPreferences
        private set
    lateinit var certificateManager: CertificateManager
        private set
    lateinit var tlsSocketFactory: TlsSocketFactory
        private set
    lateinit var pairingManager: PairingManager
        private set
    lateinit var fileTransferManager: FileTransferManager
        private set
    lateinit var connectionManager: ConnectionManager
        private set
    lateinit var discoveryManager: DiscoveryManager
        private set
    lateinit var pluginManager: PluginManager
        private set
    lateinit var mediaSessionManager: LinkDeckMediaSessionManager
        private set
    lateinit var screenSharePlugin: ScreenSharePlugin
        private set

    // Active target device ID (user selected in UI or first active connection)
    var activeTargetDeviceId: String? = null
        set(value) {
            field = value
            _activeTargetDeviceIdFlow.value = value
        }

    private val _activeTargetDeviceIdFlow = MutableStateFlow<String?>(null)
    val activeTargetDeviceIdFlow: StateFlow<String?> = _activeTargetDeviceIdFlow.asStateFlow()

    private val _isReadyFlow = MutableStateFlow(false)
    val isReadyFlow: StateFlow<Boolean> = _isReadyFlow.asStateFlow()

    private var wakeLock: PowerManager.WakeLock? = null
    private var wifiLock: WifiManager.WifiLock? = null
    private var callStateReceiver: CallStateReceiver? = null
    private var screenWakeReceiver: BroadcastReceiver? = null

    inner class LocalBinder : Binder() {
        fun getService(): LinkDeckService = this@LinkDeckService
    }

    override fun onBind(intent: Intent?): IBinder = binder

    override fun onCreate() {
        super.onCreate()
        Logger.i("LinkDeckService", "LinkDeckService creating")

        preferences = AppPreferences(this)
        createNotificationChannel()

        // Start foreground immediately
        startForegroundServiceNotification("Initializing LinkDeck...")

        serviceScope.launch(Dispatchers.IO) {
            initCoreComponents()
        }
    }

    private suspend fun initCoreComponents() {
        val deviceId = preferences.deviceIdFlow.first()
        val deviceName = preferences.deviceNameFlow.first()

        certificateManager = CertificateManager(filesDir)
        val (privateKey, cert) = certificateManager.getOrCreateIdentity(deviceId)
        tlsSocketFactory = TlsSocketFactory(privateKey, cert)

        pairingManager = PairingManager(filesDir, serviceScope)

        val stagingDir = File(cacheDir, "transfers").apply { mkdirs() }
        fileTransferManager = FileTransferManager(tlsSocketFactory, serviceScope, stagingDir)

        val allPluginNames = listOf(
            "media", "volume", "clipboard", "power", "input", "notification",
            "file", "status", "command", "phone", "findphone", "screenshot",
            "wol", "mic", "lock", "ping", "screen"
        )

        connectionManager = ConnectionManager(
            context = this@LinkDeckService,
            scope = serviceScope,
            tlsSocketFactory = tlsSocketFactory,
            pairingManager = pairingManager,
            localDeviceId = deviceId,
            localDeviceName = deviceName,
            localPlugins = allPluginNames,
            onPacketReceived = { conn, packet ->
                serviceScope.launch {
                    pluginManager.routePacket(conn, packet)
                }
            }
        )

        discoveryManager = DiscoveryManager(
            context = this@LinkDeckService,
            scope = serviceScope,
            localDeviceId = deviceId,
            localDeviceName = deviceName,
            localPlugins = allPluginNames
        )

        // Instantiate and register all 16 plugins
        pluginManager = PluginManager(pairingManager)
        val mediaPlugin = MediaPlugin(this@LinkDeckService, serviceScope, connectionManager, fileTransferManager)
        val volumePlugin = VolumePlugin(this@LinkDeckService, connectionManager)
        val clipboardPlugin = ClipboardPlugin(this@LinkDeckService, preferences, connectionManager, fileTransferManager)
        val powerPlugin = PowerPlugin(connectionManager)
        val inputPlugin = InputPlugin(connectionManager)
        val notifPlugin = NotificationMirrorPlugin(this@LinkDeckService)
        // Resolve the active listener at action time, whichever service started first.
        notifPlugin.onReplyReceived = { key, text ->
            LinkDeckNotificationListenerService.instance?.replyToNotification(key, text)
        }
        notifPlugin.onDismissReceived = { key ->
            LinkDeckNotificationListenerService.instance?.dismissNotification(key)
        }
        val filePlugin = FilePlugin(this@LinkDeckService, serviceScope, preferences, connectionManager, fileTransferManager)
        val statusPlugin = StatusPlugin(this@LinkDeckService, connectionManager)
        val commandPlugin = CommandPlugin(connectionManager)
        val phonePlugin = PhonePlugin(this@LinkDeckService, connectionManager)
        val findPhonePlugin = FindPhonePlugin(this@LinkDeckService, serviceScope)
        val screenshotPlugin = ScreenshotPlugin(connectionManager, fileTransferManager)
        val wolPlugin = WolPlugin()
        val micPlugin = MicPlugin(connectionManager)
        val lockPlugin = LockPlugin(this@LinkDeckService, connectionManager)
        val pingPlugin = PingPlugin(connectionManager)
        screenSharePlugin = ScreenSharePlugin(this@LinkDeckService, serviceScope, connectionManager, tlsSocketFactory)

        pluginManager.registerPlugin(mediaPlugin)
        pluginManager.registerPlugin(volumePlugin)
        pluginManager.registerPlugin(clipboardPlugin)
        pluginManager.registerPlugin(powerPlugin)
        pluginManager.registerPlugin(inputPlugin)
        pluginManager.registerPlugin(notifPlugin)
        pluginManager.registerPlugin(filePlugin)
        pluginManager.registerPlugin(statusPlugin)
        pluginManager.registerPlugin(commandPlugin)
        pluginManager.registerPlugin(phonePlugin)
        pluginManager.registerPlugin(findPhonePlugin)
        pluginManager.registerPlugin(screenshotPlugin)
        pluginManager.registerPlugin(wolPlugin)
        pluginManager.registerPlugin(micPlugin)
        pluginManager.registerPlugin(lockPlugin)
        pluginManager.registerPlugin(pingPlugin)
        pluginManager.registerPlugin(screenSharePlugin)

        pluginManager.initializeAll()

        // Expose PC media to Android MediaSession
        mediaSessionManager = withContext(Dispatchers.Main) {
            LinkDeckMediaSessionManager(
                context = this@LinkDeckService,
                mediaPlugin = mediaPlugin,
                getActiveDeviceId = { activeTargetDeviceId }
            )
        }

        serviceScope.launch {
            combine(activeTargetDeviceIdFlow, connectionManager.activeConnections, mediaPlugin.sessions) { id, peers, sessions ->
                id?.let { peers[it] }?.let { sessions[it] } ?: PcMediaState()
            }.distinctUntilChanged().collect { state ->
                mediaSessionManager.updateMediaState(state)
                MediaControlWidgetUpdater.update(this@LinkDeckService, state)
            }
        }

        serviceScope.launch(Dispatchers.IO) {
            pairingManager.pairedDevices.collect { devices ->
                fileTransferManager.resumeCache.prune(devices.filter { "file" in it.enabledPlugins }
                    .map { it.deviceId }.toSet())
            }
        }

        // Start network listeners
        connectionManager.start()
        discoveryManager.start()
        registerSystemReceivers()

        // Monitor connections and update foreground notification
        serviceScope.launch {
            connectionManager.activeConnections.collect { connections ->
                notifPlugin.pruneSessions()
                if (connections.isNotEmpty()) {
                    if (activeTargetDeviceId == null || !connections.containsKey(activeTargetDeviceId)) {
                        activeTargetDeviceId = connections.values.first().remoteDeviceId
                    }
                    val current = connections[activeTargetDeviceId] ?: connections.values.first()
                    val name = current.remoteDeviceName ?: "PC"
                    updateNotification("Connected to $name")
                } else {
                    activeTargetDeviceId = null
                    updateNotification("Searching for LinkDeck on Wi-Fi...")
                }
            }
        }

        // Auto-connect to paired devices when discovered on LAN
        serviceScope.launch {
            discoveryManager.discoveredDevices.collect { discoveredMap ->
                val active = connectionManager.activeConnections.value
                for (dev in discoveredMap.values) {
                    val paired = pairingManager.getPairedDevice(dev.deviceId)
                    if (paired != null && !active.containsKey(dev.deviceId)) {
                        connectionManager.connectToDevice(dev.host, dev.port, paired.certFingerprint)
                    }
                }
            }
        }

        withContext(Dispatchers.Main.immediate) {
            instance = this@LinkDeckService
            _isReadyFlow.value = true
            LinkDeckNotificationListenerService.instance?.publishCurrentMediaState()
        }
        Logger.i("LinkDeckService", "Core components and network engines started")
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_STOP -> {
                stopSelf()
                return START_NOT_STICKY
            }
        }
        return START_STICKY
    }

    private fun createNotificationChannel() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val channel = NotificationChannel(
                CHANNEL_ID,
                "LinkDeck Service",
                NotificationManager.IMPORTANCE_LOW
            ).apply {
                description = "Keeps LinkDeck Wi-Fi remote connection active in the background"
                setShowBadge(false)
            }
            val nm = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
            nm.createNotificationChannel(channel)
        }
    }

    private fun startForegroundServiceNotification(statusText: String) {
        val notification = buildNotification(statusText)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            startForeground(
                NOTIFICATION_ID,
                notification,
                ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE
            )
        } else {
            startForeground(NOTIFICATION_ID, notification)
        }
    }

    /** Promote the already-running connection service while an approved capture session is active. */
    fun enterScreenCaptureForeground() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) return
        startForeground(
            NOTIFICATION_ID,
            buildNotification("Sharing screen with LinkDeck"),
            ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE or
                ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION
        )
    }

    fun leaveScreenCaptureForeground() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) return
        startForeground(
            NOTIFICATION_ID,
            buildNotification("LinkDeck connected"),
            ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE
        )
    }

    private fun updateNotification(statusText: String) {
        val notification = buildNotification(statusText)
        val nm = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        nm.notify(NOTIFICATION_ID, notification)
    }

    private fun buildNotification(statusText: String): Notification {
        val openAppIntent = Intent(this, MainActivity::class.java)
        val openPendingIntent = PendingIntent.getActivity(
            this, 0, openAppIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) PendingIntent.FLAG_IMMUTABLE else 0)
        )

        val sendClipIntent = Intent(this, MainActivity::class.java).apply {
            action = ACTION_SEND_CLIPBOARD
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
        }
        val sendClipPendingIntent = PendingIntent.getActivity(
            this, 1, sendClipIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) PendingIntent.FLAG_IMMUTABLE else 0)
        )

        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(android.R.drawable.stat_notify_sync)
            .setContentTitle("LinkDeck")
            .setContentText(statusText)
            .setContentIntent(openPendingIntent)
            .setOngoing(true)
            .setPriority(NotificationCompat.PRIORITY_LOW)
            .addAction(android.R.drawable.ic_menu_send, "Send Clipboard", sendClipPendingIntent)
            .build()
    }

    fun acquireTransferLocks() {
        if (wakeLock == null) {
            val pm = getSystemService(Context.POWER_SERVICE) as PowerManager
            wakeLock = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "LinkDeck:TransferWakeLock")
        }
        if (wifiLock == null) {
            val wm = applicationContext.getSystemService(Context.WIFI_SERVICE) as WifiManager
            wifiLock = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                wm.createWifiLock(WifiManager.WIFI_MODE_FULL_LOW_LATENCY, "LinkDeck:WifiLock")
            } else {
                @Suppress("DEPRECATION")
                wm.createWifiLock(WifiManager.WIFI_MODE_FULL, "LinkDeck:WifiLock")
            }
        }
        wakeLock?.acquire(10 * 60 * 1000L) // Max 10 minutes
        wifiLock?.acquire()
    }

    fun releaseTransferLocks() {
        if (wakeLock?.isHeld == true) wakeLock?.release()
        if (wifiLock?.isHeld == true) wifiLock?.release()
    }

    private fun registerSystemReceivers() {
        try {
            callStateReceiver = CallStateReceiver()
            registerReceiver(callStateReceiver, IntentFilter(TelephonyManager.ACTION_PHONE_STATE_CHANGED))
        } catch (e: Exception) {
            Logger.w("LinkDeckService", "Call receiver registration warning: ${e.message}")
        }

        try {
            screenWakeReceiver = object : BroadcastReceiver() {
                override fun onReceive(context: Context, intent: Intent) {
                    if (intent.action == Intent.ACTION_SCREEN_ON) {
                        Logger.d("LinkDeckService", "Screen woke up, checking paired connections")
                        if (::connectionManager.isInitialized) {
                            connectionManager.retryAllDisconnectedNow()
                        }
                    }
                }
            }
            registerReceiver(screenWakeReceiver, IntentFilter(Intent.ACTION_SCREEN_ON))
        } catch (e: Exception) {
            Logger.w("LinkDeckService", "Screen wake receiver warning: ${e.message}")
        }
    }

    override fun onDestroy() {
        Logger.i("LinkDeckService", "LinkDeckService stopping")
        if (instance === this) instance = null
        _isReadyFlow.value = false

        try {
            callStateReceiver?.let { unregisterReceiver(it) }
            screenWakeReceiver?.let { unregisterReceiver(it) }
        } catch (_: Exception) {
        }

        // Restore the alarm level before cancelling the plugin scope.
        if (::pluginManager.isInitialized) {
            (pluginManager.getPlugin("findphone") as? FindPhonePlugin)?.stopRinging()
        }
        if (::discoveryManager.isInitialized) discoveryManager.stop()
        if (::connectionManager.isInitialized) connectionManager.stop()
        if (::pluginManager.isInitialized) {
            serviceScope.launch { pluginManager.shutdownAll() }
        }
        if (::mediaSessionManager.isInitialized) mediaSessionManager.release()

        releaseTransferLocks()
        serviceScope.cancel()

        super.onDestroy()
    }
}
