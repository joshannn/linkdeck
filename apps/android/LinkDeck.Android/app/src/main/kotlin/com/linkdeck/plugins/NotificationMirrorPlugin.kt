package com.linkdeck.plugins

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import com.linkdeck.MainActivity
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import com.linkdeck.util.Logger
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put
import kotlinx.coroutines.flow.first
import com.linkdeck.util.AppPreferences

/**
 * Handles mirroring phone notifications to PC and processing remote dismiss/reply actions.
 */
class NotificationMirrorPlugin(
    private val context: Context
) : Plugin {
    override val name: String = "notification"
    override val packetTypePrefix: String = "linkdeck.notification."

    var onReplyReceived: ((notifId: String, text: String) -> Unit)? = null
    var onDismissReceived: ((notifId: String) -> Unit)? = null

    private val notificationManager = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
    private val routes = NotificationRoutes<DeviceConnection>()
    private val inbound = Mutex()

    override suspend fun initialize() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            notificationManager.createNotificationChannel(
                NotificationChannel(WINDOWS_CHANNEL_ID, "Windows notifications", NotificationManager.IMPORTANCE_DEFAULT).apply {
                    description = "Notifications forwarded from a paired LinkDeck PC"
                }
            )
        }
        Logger.d("NotificationMirrorPlugin", "Notification mirror plugin initialized")
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        // A dismissal must wait for any earlier post still reading DND preferences.
        inbound.withLock {
            if (!connection.allows(packet.type, sending = false)) return
            val id = packet.body["id"]?.jsonPrimitive?.content ?: return
            val tag = windowsAlertTag(connection.remoteDeviceId, connection.remoteFingerprint, id)
            when (packet.type) {
                PacketType.NOTIFICATION_POST -> {
                    if (tag == null || packet.body["source"]?.jsonPrimitive?.content != "windows") return
                    postWindowsNotification(
                        connection, tag,
                        packet.body["app"]?.jsonPrimitive?.content ?: "Windows",
                        packet.body["title"]?.jsonPrimitive?.content ?: "",
                        packet.body["text"]?.jsonPrimitive?.content ?: ""
                    )
                }
                PacketType.NOTIFICATION_REPLY -> {
                    if (!connection.allows(PacketType.NOTIFICATION_POST, sending = true)) return
                    val key = routes.resolve(connection, id, reply = true) ?: return
                    val text = packet.body["text"]?.jsonPrimitive?.content ?: return
                    if (text.isNotBlank()) onReplyReceived?.invoke(key, text)
                }
                PacketType.NOTIFICATION_DISMISS -> {
                    if (tag != null) {
                        notificationManager.cancel(tag, 0)
                    } else if (connection.allows(PacketType.NOTIFICATION_POST, sending = true)) {
                        val key = routes.resolve(connection, id, reply = false) ?: return
                        onDismissReceived?.invoke(key)
                    }
                }
            }
        }
    }

    fun mirrorNotification(peers: List<DeviceConnection>, key: String, appName: String,
                           title: String, text: String, isRepliable: Boolean) {
        for (peer in peers) {
            routes.post(peer, key, isRepliable, ::dismiss) { id ->
                val body = buildJsonObject {
                    put("id", id)
                    put("app", appName)
                    put("title", title)
                    put("text", text)
                    put("repliable", isRepliable)
                    put("iconAvailable", false)
                }
                peer.send(Packet(type = PacketType.NOTIFICATION_POST, body = body))
            }
        }
    }

    fun removeNotification(key: String) = routes.remove(key, ::dismiss)

    fun pruneSessions() = routes.prune { it.allows(PacketType.NOTIFICATION_POST, sending = true) }

    fun clearSessions() = routes.prune { false }

    private fun dismiss(peer: DeviceConnection, id: String) {
        peer.send(Packet(type = PacketType.NOTIFICATION_DISMISS, body = buildJsonObject { put("id", id) }))
    }

    private suspend fun postWindowsNotification(connection: DeviceConnection, tag: String,
                                                appName: String, title: String, text: String) {
        if (AppPreferences(context).dndModeFlow.first()) {
            Logger.i("NotificationMirrorPlugin", "Skipped Windows alert because Do Not Disturb is enabled")
            return
        }
        if (title.isBlank() && text.isBlank()) {
            Logger.w("NotificationMirrorPlugin", "Skipped Windows alert because it has no display text")
            return
        }
        if (!NotificationManagerCompat.from(context).areNotificationsEnabled()) {
            Logger.w("NotificationMirrorPlugin", "Cannot display Windows alert because Android notifications are disabled")
            return
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O &&
            notificationManager.getNotificationChannel(WINDOWS_CHANNEL_ID)?.importance == NotificationManager.IMPORTANCE_NONE) {
            Logger.w("NotificationMirrorPlugin", "Cannot display Windows alert because its Android notification channel is disabled")
            return
        }

        if (!connection.allows(PacketType.NOTIFICATION_POST, sending = false)) return
        val openIntent = Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP
        }
        val pendingIntent = PendingIntent.getActivity(
            context,
            0,
            openIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) PendingIntent.FLAG_IMMUTABLE else 0)
        )
        val notification = NotificationCompat.Builder(context, WINDOWS_CHANNEL_ID)
            .setSmallIcon(android.R.drawable.stat_notify_more)
            .setContentTitle(if (title.isBlank()) appName else "$appName · $title")
            .setContentText(text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text))
            .setContentIntent(pendingIntent)
            .setOnlyAlertOnce(true)
            .setAutoCancel(true)
            .setCategory(NotificationCompat.CATEGORY_MESSAGE)
            .build()

        try {
            notificationManager.notify(tag, 0, notification)
            Logger.i("NotificationMirrorPlugin", "Displayed Windows alert on Android")
        } catch (e: SecurityException) {
            Logger.e("NotificationMirrorPlugin", "Android denied permission to display a Windows alert", e)
        }
    }

    override suspend fun shutdown() {
        clearSessions()
        onReplyReceived = null
        onDismissReceived = null
    }

    private companion object {
        const val WINDOWS_CHANNEL_ID = "linkdeck_windows_notifications"
    }
}
