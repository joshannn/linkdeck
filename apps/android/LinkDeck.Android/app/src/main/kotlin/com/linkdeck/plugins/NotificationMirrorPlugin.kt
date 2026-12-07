package com.linkdeck.plugins

import com.linkdeck.protocol.ConnectionManager
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import com.linkdeck.util.Logger
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put

/**
 * Handles mirroring phone notifications to PC and processing remote dismiss/reply actions.
 */
class NotificationMirrorPlugin(
    private val connectionManager: ConnectionManager
) : Plugin {
    override val name: String = "notification"
    override val packetTypePrefix: String = "linkdeck.notification."

    var onReplyReceived: ((notifId: String, text: String) -> Unit)? = null
    var onDismissReceived: ((notifId: String) -> Unit)? = null

    override suspend fun initialize() {
        Logger.d("NotificationMirrorPlugin", "Notification mirror plugin initialized")
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        when (packet.type) {
            PacketType.NOTIFICATION_REPLY -> {
                val notifId = packet.body["id"]?.jsonPrimitive?.content ?: return
                val text = packet.body["text"]?.jsonPrimitive?.content ?: return
                Logger.i("NotificationMirrorPlugin", "Received reply from PC for notification $notifId")
                onReplyReceived?.invoke(notifId, text)
            }
            PacketType.NOTIFICATION_DISMISS -> {
                val notifId = packet.body["id"]?.jsonPrimitive?.content ?: return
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

    override suspend fun shutdown() {
        onReplyReceived = null
        onDismissReceived = null
    }
}
