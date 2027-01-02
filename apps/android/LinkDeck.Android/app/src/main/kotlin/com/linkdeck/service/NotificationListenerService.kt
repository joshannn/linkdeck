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
import com.linkdeck.protocol.PacketType
import com.linkdeck.util.AppPreferences
import com.linkdeck.util.Logger
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch

/**
 * Intercepts incoming Android notifications for desktop mirroring,
 * performs remote inline replies and dismissals, and observes active phone media playback.
 */
class LinkDeckNotificationListenerService : NotificationListenerService() {

    companion object {
        @Volatile var instance: LinkDeckNotificationListenerService? = null
            private set
    }

    private val serviceScope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private val pending = mutableMapOf<String, Any>()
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

    override fun onListenerConnected() {
        super.onListenerConnected()
        if (instance === this) return
        instance = this
        setupMediaSessionMonitoring()
    }

    private fun detach() {
        pending.clear()
        if (instance === this) {
            instance = null
            notificationPlugin()?.clearSessions()
        }
        runCatching { observedController?.unregisterCallback(controllerCallback) }
        runCatching { mediaSessionManager?.removeOnActiveSessionsChangedListener(sessionsChangedListener) }
        observedController = null
        activeControllers = emptyList()
        mediaSessionManager = null
    }

    override fun onListenerDisconnected() {
        detach()
        super.onListenerDisconnected()
    }

    override fun onDestroy() {
        detach()
        serviceScope.cancel()
        super.onDestroy()
    }

    override fun onNotificationPosted(sbn: StatusBarNotification?) {
        if (sbn == null || instance !== this) return

        // Skip our own persistent service and media playback notifications
        if (sbn.packageName == packageName) return

        Logger.d("NotifListener", "Observed a non-LinkDeck notification")

        val service = LinkDeckService.instance ?: run {
            Logger.w("NotifListener", "Cannot mirror notification because LinkDeckService is not running")
            return
        }

        val notifId = sbn.key
        pending.remove(notifId)
        val plugin = notificationPlugin() ?: return
        val peers = service.connectionManager.activeConnections.value.values.filter {
            it.allows(PacketType.NOTIFICATION_POST, sending = true)
        }
        if (peers.isEmpty()) {
            plugin.pruneSessions()
            return
        }
        val notification = sbn.notification ?: return
        val extras = notification.extras ?: return

        val title = extras.getCharSequence(Notification.EXTRA_TITLE)?.toString() ?: ""
        val text = extras.getCharSequence(Notification.EXTRA_TEXT)?.toString()
            ?: extras.getCharSequence(Notification.EXTRA_BIG_TEXT)?.toString()
            ?: ""

        if (title.isEmpty() && text.isEmpty()) return plugin.removeNotification(notifId)

        val pm = packageManager
        val appName = try {
            val appInfo = pm.getApplicationInfo(sbn.packageName, 0)
            pm.getApplicationLabel(appInfo).toString()
        } catch (_: Exception) {
            sbn.packageName
        }

        val hasReply = findReplyAction(notification) != null
        // Listener callbacks run on Main. Ignore a suspended lookup after a newer
        // update, removal, or listener disconnect invalidates this generation.
        val generation = Any()
        pending[notifId] = generation
        serviceScope.launch {
            val isDnd = try {
                AppPreferences(applicationContext).dndModeFlow.first()
            } catch (_: Exception) {
                true
            }
            if (pending[notifId] !== generation) return@launch
            pending.remove(notifId)
            if (instance !== this@LinkDeckNotificationListenerService || LinkDeckService.instance !== service) return@launch
            if (isDnd) {
                plugin.removeNotification(notifId)
                return@launch
            }
            plugin.mirrorNotification(peers, notifId, appName, title, text, hasReply)
        }
    }

    private fun notificationPlugin() =
        LinkDeckService.instance?.pluginManager?.getPlugin("notification") as? NotificationMirrorPlugin

    override fun onNotificationRemoved(sbn: StatusBarNotification?) {
        if (sbn == null || sbn.packageName == packageName || instance !== this) return
        pending.remove(sbn.key)
        notificationPlugin()?.removeNotification(sbn.key)
    }

    internal fun replyToNotification(notifKey: String, replyText: String) {
        if (pending.containsKey(notifKey)) return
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
            Logger.i("NotifListener", "Dispatched inline reply")
        } catch (e: Exception) {
            Logger.e("NotifListener", "Failed to send inline reply: ${e.message}", e)
        }
    }

    internal fun dismissNotification(notifKey: String) {
        if (pending.containsKey(notifKey)) return
        try {
            cancelNotification(notifKey)
            Logger.i("NotifListener", "Cancelled mirrored notification")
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
