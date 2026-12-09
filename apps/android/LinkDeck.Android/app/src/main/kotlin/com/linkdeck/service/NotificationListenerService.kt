package com.linkdeck.service

import android.app.Notification
import android.app.RemoteInput
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.media.MediaMetadata
import android.media.session.MediaController
import android.media.session.MediaSessionManager
import android.media.session.PlaybackState
import android.os.Bundle
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import androidx.core.app.NotificationCompat
import com.linkdeck.plugins.MediaPlugin
import com.linkdeck.plugins.NotificationMirrorPlugin
import com.linkdeck.util.AppPreferences
import com.linkdeck.util.Logger
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch

/**
 * Intercepts incoming Android notifications for desktop mirroring,
 * performs remote inline replies and dismissals, and observes active phone media playback.
 */
class LinkDeckNotificationListenerService : NotificationListenerService() {

    companion object {
        var instance: LinkDeckNotificationListenerService? = null
            private set
    }

    private val serviceScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var mediaSessionManager: MediaSessionManager? = null
    private var activeControllers: List<MediaController> = emptyList()
    private var observedController: MediaController? = null

    private val controllerCallback = object : MediaController.Callback() {
        override fun onPlaybackStateChanged(state: PlaybackState?) {
            publishCurrentMediaState()
        }

        override fun onMetadataChanged(metadata: MediaMetadata?) {
            publishCurrentMediaState()
        }
    }

    private val sessionsChangedListener = MediaSessionManager.OnActiveSessionsChangedListener { controllers ->
        activeControllers = controllers ?: emptyList()
        observeActiveMediaControllers()
    }

    override fun onCreate() {
        super.onCreate()
        instance = this
        Logger.i("NotifListener", "Notification listener service created")
        setupMediaSessionMonitoring()
    }

    override fun onDestroy() {
        instance = null
        try {
            observedController?.unregisterCallback(controllerCallback)
            mediaSessionManager?.removeOnActiveSessionsChangedListener(sessionsChangedListener)
        } catch (_: Exception) {
        }
        super.onDestroy()
    }

    override fun onListenerConnected() {
        super.onListenerConnected()
        Logger.i("NotifListener", "Notification listener connected and authorized")
        setupMediaSessionMonitoring()
        wirePluginActions()
    }

    private fun wirePluginActions() {
        val service = LinkDeckService.instance ?: return
        val notifPlugin = service.pluginManager.getPlugin("notification") as? NotificationMirrorPlugin ?: return

        notifPlugin.onReplyReceived = { notifId, text ->
            replyToNotification(notifId, text)
        }
        notifPlugin.onDismissReceived = { notifId ->
            dismissNotification(notifId)
        }
    }

    override fun onNotificationPosted(sbn: StatusBarNotification?) {
        if (sbn == null) return

        // Skip our own persistent service and media playback notifications
        if (sbn.packageName == packageName) return

        Logger.d("NotifListener", "Observed a non-LinkDeck notification")

        val service = LinkDeckService.instance ?: run {
            Logger.w("NotifListener", "Cannot mirror notification because LinkDeckService is not running")
            return
        }

        val notification = sbn.notification ?: return
        val extras = notification.extras ?: return

        val title = extras.getCharSequence(Notification.EXTRA_TITLE)?.toString() ?: ""
        val text = extras.getCharSequence(Notification.EXTRA_TEXT)?.toString()
            ?: extras.getCharSequence(Notification.EXTRA_BIG_TEXT)?.toString()
            ?: ""

        if (title.isEmpty() && text.isEmpty()) return

        val pm = packageManager
        val appName = try {
            val appInfo = pm.getApplicationInfo(sbn.packageName, 0)
            pm.getApplicationLabel(appInfo).toString()
        } catch (_: Exception) {
            sbn.packageName
        }

        val hasReply = findReplyAction(notification) != null
        val notifId = sbn.key

        serviceScope.launch {
            val isDnd = try {
                AppPreferences(applicationContext).dndModeFlow.first()
            } catch (_: Exception) {
                false
            }
            if (isDnd) {
                Logger.d("NotifListener", "Skipped notification mirror because Do Not Disturb is enabled")
                return@launch
            }

            val notifPlugin = service.pluginManager.getPlugin("notification") as? NotificationMirrorPlugin
            if (notifPlugin == null) {
                Logger.w("NotifListener", "Cannot mirror notification because the notification plugin is unavailable")
                return@launch
            }
            val connectedDevices = service.connectionManager.activeConnections.value.size
            if (connectedDevices == 0) {
                Logger.w("NotifListener", "Cannot mirror notification because no paired PC is connected")
                return@launch
            }
            notifPlugin.mirrorNotification(notifId, appName, title, text, hasReply)
            Logger.i("NotifListener", "Sent Android notification to $connectedDevices connected PC(s)")
        }
    }

    override fun onNotificationRemoved(sbn: StatusBarNotification?) {
        // Handled if needed
    }

    private fun replyToNotification(notifKey: String, replyText: String) {
        try {
            val activeNotifs = activeNotifications ?: return
            val sbn = activeNotifs.firstOrNull { it.key == notifKey } ?: return
            val action = findReplyAction(sbn.notification) ?: return
            val remoteInput = findRemoteInput(action) ?: return

            val intent = Intent()
            val bundle = Bundle().apply {
                putCharSequence(remoteInput.resultKey, replyText)
            }
            RemoteInput.addResultsToIntent(arrayOf(remoteInput), intent, bundle)

            action.actionIntent.send(this, 0, intent)
            Logger.i("NotifListener", "Dispatched inline reply for notification $notifKey")
        } catch (e: Exception) {
            Logger.e("NotifListener", "Failed to send inline reply: ${e.message}", e)
        }
    }

    private fun dismissNotification(notifKey: String) {
        try {
            cancelNotification(notifKey)
            Logger.i("NotifListener", "Cancelled notification $notifKey")
        } catch (e: Exception) {
            Logger.w("NotifListener", "Failed to cancel notification: ${e.message}")
        }
    }

    private fun findReplyAction(notification: Notification): Notification.Action? {
        val actions = notification.actions ?: return null
        for (action in actions) {
            if (findRemoteInput(action) != null) {
                return action
            }
        }
        return null
    }

    private fun findRemoteInput(action: Notification.Action): RemoteInput? {
        val inputs = action.remoteInputs ?: return null
        for (input in inputs) {
            if (input.allowFreeFormInput) {
                return input
            }
        }
        return null
    }

    // --- MediaSession Monitoring (Phone Media -> PC) ---

    private fun setupMediaSessionMonitoring() {
        try {
            mediaSessionManager = getSystemService(Context.MEDIA_SESSION_SERVICE) as? MediaSessionManager
            val component = ComponentName(this, LinkDeckNotificationListenerService::class.java)
            mediaSessionManager?.addOnActiveSessionsChangedListener(sessionsChangedListener, component)
            activeControllers = mediaSessionManager?.getActiveSessions(component) ?: emptyList()
            observeActiveMediaControllers()
        } catch (e: Exception) {
            Logger.w("NotifListener", "MediaSessionManager access restricted: ${e.message}")
        }
    }

    private fun observeActiveMediaControllers() {
        val primary = activeControllers.firstOrNull { it.packageName != packageName }
        if (observedController?.sessionToken != primary?.sessionToken) {
            try {
                observedController?.unregisterCallback(controllerCallback)
            } catch (_: Exception) {
            }
            observedController = primary
            try {
                observedController?.registerCallback(controllerCallback)
            } catch (_: Exception) {
            }
        }
        publishCurrentMediaState()
    }

    fun publishCurrentMediaState() {
        val primary = activeControllers.firstOrNull { it.packageName != packageName } ?: return
        val metadata = primary.metadata
        val pbState = primary.playbackState

        val title = metadata?.getString(MediaMetadata.METADATA_KEY_TITLE) ?: ""
        val artist = metadata?.getString(MediaMetadata.METADATA_KEY_ARTIST) ?: ""
        val album = metadata?.getString(MediaMetadata.METADATA_KEY_ALBUM) ?: ""
        val duration = metadata?.getLong(MediaMetadata.METADATA_KEY_DURATION) ?: 0L
        val position = pbState?.position ?: 0L
        val isPlaying = pbState?.state == PlaybackState.STATE_PLAYING

        val app = try {
            val ai = packageManager.getApplicationInfo(primary.packageName, 0)
            packageManager.getApplicationLabel(ai).toString()
        } catch (_: Exception) {
            primary.packageName
        }

        val service = LinkDeckService.instance
        val mediaPlugin = service?.pluginManager?.getPlugin("media") as? MediaPlugin
        mediaPlugin?.reportPhoneMediaState(title, artist, album, app, isPlaying, position, duration)
    }

    fun executePhoneMediaCommand(action: String, value: Long?) {
        val primary = activeControllers.firstOrNull { it.packageName != packageName } ?: return
        val controls = primary.transportControls
        when (action.lowercase()) {
            "play" -> controls.play()
            "pause" -> controls.pause()
            "toggle" -> {
                if (primary.playbackState?.state == PlaybackState.STATE_PLAYING) {
                    controls.pause()
                } else {
                    controls.play()
                }
            }
            "stop" -> controls.stop()
            "next" -> controls.skipToNext()
            "previous" -> controls.skipToPrevious()
            "seek" -> if (value != null) controls.seekTo(value)
        }
    }
}
