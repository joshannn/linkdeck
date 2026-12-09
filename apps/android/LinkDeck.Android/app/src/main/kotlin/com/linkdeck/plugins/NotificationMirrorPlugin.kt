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
import com.linkdeck.protocol.ConnectionManager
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
    private val context: Context,
    private val connectionManager: ConnectionManager
) : Plugin {
    override val name: String = "notification"
    override val packetTypePrefix: String = "linkdeck.notification."

    var onReplyReceived: ((notifId: String, text: String) -> Unit)? = null
    var onDismissReceived: ((notifId: String) -> Unit)? = null

    private val notificationManager = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
    private val windowsNotificationIds = mutableMapOf<String, Int>()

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
        when (packet.type) {
            PacketType.NOTIFICATION_POST -> {
                if (packet.body["source"]?.jsonPrimitive?.content != "windows") {
                    Logger.w("NotificationMirrorPlugin", "Ignored notification packet without Windows source")
                    return
                }
                val id = packet.body["id"]?.jsonPrimitive?.content
                if (id.isNullOrBlank()) {
                    Logger.w("NotificationMirrorPlugin", "Ignored Windows notification without an ID")
                    return
                }
                Logger.i("NotificationMirrorPlugin", "Received Windows notification packet")
                postWindowsNotification(
                    id,
                    packet.body["app"]?.jsonPrimitive?.content ?: "Windows",
                    packet.body["title"]?.jsonPrimitive?.content ?: "",
                    packet.body["text"]?.jsonPrimitive?.content ?: ""
                )
            }
            PacketType.NOTIFICATION_REPLY -> {
                val notifId = packet.body["id"]?.jsonPrimitive?.content ?: return
                val text = packet.body["text"]?.jsonPrimitive?.content ?: return
                Logger.i("NotificationMirrorPlugin", "Received reply from PC for notification $notifId")
                onReplyReceived?.invoke(notifId, text)
            }
            PacketType.NOTIFICATION_DISMISS -> {
                val notifId = packet.body["id"]?.jsonPrimitive?.content ?: return
                if (notifId.startsWith(WINDOWS_ID_PREFIX) || notifId.isNotEmpty() && notifId.all(Char::isDigit)) {
                    val windowsId = if (notifId.startsWith(WINDOWS_ID_PREFIX)) notifId else "$WINDOWS_ID_PREFIX$notifId"
                    cancelWindowsNotification(windowsId)
                    return
                }
                Logger.i("NotificationMirrorPlugin", "Received dismiss from PC for notification $notifId")
                onDismissReceived?.invoke(notifId)
            }
        }
    }

    fun mirrorNotification(id: String, appName: String, title: String, text: String, isRepliable: Boolean) {
        val body = buildJsonObject {
            put("id", id)
            put("app", appName)
            put("title", title)
            put("text", text)
            put("repliable", isRepliable)
            put("iconAvailable", false)
        }
        connectionManager.broadcast(Packet(type = PacketType.NOTIFICATION_POST, body = body))
    }

    private suspend fun postWindowsNotification(id: String, appName: String, title: String, text: String) {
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

        val remoteId = "$WINDOWS_ID_PREFIX$id"
        val localId = remoteId.hashCode()
        val openIntent = Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP
        }
        val pendingIntent = PendingIntent.getActivity(
            context,
            localId,
            openIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) PendingIntent.FLAG_IMMUTABLE else 0)
        )
        val notification = NotificationCompat.Builder(context, WINDOWS_CHANNEL_ID)
            .setSmallIcon(android.R.drawable.stat_notify_more)
            .setContentTitle(if (title.isBlank()) appName else "$appName · $title")
            .setContentText(text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text))
            .setContentIntent(pendingIntent)
            .setAutoCancel(true)
            .setCategory(NotificationCompat.CATEGORY_MESSAGE)
            .build()

        windowsNotificationIds[remoteId] = localId
        try {
            notificationManager.notify(localId, notification)
            Logger.i("NotificationMirrorPlugin", "Displayed Windows alert on Android")
        } catch (e: SecurityException) {
            Logger.e("NotificationMirrorPlugin", "Android denied permission to display a Windows alert", e)
        }
    }

    private fun cancelWindowsNotification(remoteId: String) {
        val localId = windowsNotificationIds.remove(remoteId) ?: remoteId.hashCode()
        notificationManager.cancel(localId)
    }

    override suspend fun shutdown() {
        onReplyReceived = null
        onDismissReceived = null
    }

    private companion object {
        const val WINDOWS_CHANNEL_ID = "linkdeck_windows_notifications"
        const val WINDOWS_ID_PREFIX = "windows:"
    }
}
