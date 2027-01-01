package com.linkdeck.protocol

import kotlinx.serialization.EncodeDefault
import kotlinx.serialization.ExperimentalSerializationApi
import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put

/**
 * Standard packet structure for all LinkDeck communication over TLS TCP.
 * Max packet size: 131,072 bytes (128 KB) excluding separate payload socket transfers.
 */
@OptIn(ExperimentalSerializationApi::class)
@Serializable
data class Packet(
    @SerialName("id")
    val id: Long = System.currentTimeMillis(),

    @SerialName("type")
    val type: String,

    @SerialName("body")
    val body: JsonObject = JsonObject(emptyMap()),

    @SerialName("payloadSize")
    @EncodeDefault
    val payloadSize: Long = 0L,

    @SerialName("payloadPort")
    @EncodeDefault
    val payloadPort: Int = 0,

    @SerialName("payloadChecksum")
    @EncodeDefault
    val payloadChecksum: String = ""
) {
    companion object {
        const val MAX_PACKET_SIZE = 131072 // 128 KB
        const val TCP_PORT = 17160
        const val UDP_PORT = 17160
        const val FILE_PORT_MIN = 17161
        const val FILE_PORT_MAX = 17260
        const val PROTOCOL_VERSION = 1
        const val HEARTBEAT_INTERVAL_MS = 10000L
        const val HEARTBEAT_TIMEOUT_MS = 25000L
        const val RECONNECT_INITIAL_MS = 1000L
        const val RECONNECT_MAX_MS = 30000L
        const val RECONNECT_MULTIPLIER = 2.0
        const val PAIRING_TIMEOUT_MS = 60000L
        const val MAX_PACKETS_PER_SECOND = 60

        val json = Json {
            ignoreUnknownKeys = true
            encodeDefaults = true
            isLenient = true
            explicitNulls = false
        }

        // --- Factory Methods ---

        fun identity(
            deviceId: String,
            deviceName: String,
            deviceType: String = "phone",
            tcpPort: Int = TCP_PORT,
            plugins: List<String>
        ): Packet {
            val body = buildJsonObject {
                put("deviceId", deviceId)
                put("deviceName", deviceName)
                put("deviceType", deviceType)
                put("protocolVersion", PROTOCOL_VERSION)
                put("fileResume", 1)
                put("tcpPort", tcpPort)
                put("plugins", JsonArray(plugins.map { JsonPrimitive(it) }))
            }
            return Packet(type = PacketType.IDENTITY, body = body)
        }

        fun ping(timestamp: Long = System.currentTimeMillis()): Packet {
            val body = buildJsonObject {
                put("timestamp", timestamp)
            }
            return Packet(type = PacketType.HEARTBEAT_PING, body = body)
        }

        fun pong(origTimestamp: Long): Packet {
            val body = buildJsonObject {
                put("timestamp", origTimestamp)
            }
            return Packet(type = PacketType.HEARTBEAT_PONG, body = body)
        }

        fun pairRequest(): Packet = Packet(type = PacketType.PAIR_REQUEST)

        fun pairAccept(): Packet = Packet(type = PacketType.PAIR_ACCEPT)

        fun pairReject(reason: String = "user_rejected"): Packet {
            val body = buildJsonObject {
                put("reason", reason)
            }
            return Packet(type = PacketType.PAIR_REJECT, body = body)
        }

        fun pairUnpair(): Packet = Packet(type = PacketType.PAIR_UNPAIR)

        fun fromJson(jsonString: String): Packet? {
            return try {
                if (jsonString.length > MAX_PACKET_SIZE) return null
                json.decodeFromString<Packet>(jsonString)
            } catch (_: Exception) {
                null
            }
        }
    }

    fun toJson(): String {
        return json.encodeToString(serializer(), this)
    }
}

/**
 * Complete catalog of packet types used in LinkDeck.
 */
object PacketType {
    const val IDENTITY = "linkdeck.identity"

    // Pairing
    const val PAIR_REQUEST = "linkdeck.pair.request"
    const val PAIR_ACCEPT = "linkdeck.pair.accept"
    const val PAIR_REJECT = "linkdeck.pair.reject"
    const val PAIR_UNPAIR = "linkdeck.pair.unpair"

    // Heartbeat
    const val HEARTBEAT_PING = "linkdeck.heartbeat.ping"
    const val HEARTBEAT_PONG = "linkdeck.heartbeat.pong"

    // Media
    const val MEDIA_REQUEST = "linkdeck.media.request"
    const val MEDIA_STATE = "linkdeck.media.state"
    const val MEDIA_COMMAND = "linkdeck.media.command"
    const val MEDIA_ALBUMART = "linkdeck.media.albumart"

    // Volume
    const val VOLUME_REQUEST = "linkdeck.volume.request"
    const val VOLUME_STATE = "linkdeck.volume.state"
    const val VOLUME_SET = "linkdeck.volume.set"

    // Clipboard
    const val CLIPBOARD_CONTENT = "linkdeck.clipboard.content"
    const val CLIPBOARD_REQUEST = "linkdeck.clipboard.request"
    const val CLIPBOARD_RECEIVED = "linkdeck.clipboard.received"
    const val CLIPBOARD_HISTORY = "linkdeck.clipboard.history"

    // Power
    const val POWER_COMMAND = "linkdeck.power.command"
    const val POWER_ACK = "linkdeck.power.ack"

    // Remote Input
    const val INPUT_MOUSE = "linkdeck.input.mouse"
    const val INPUT_KEYBOARD = "linkdeck.input.keyboard"
    const val INPUT_PRESENTATION = "linkdeck.input.presentation"

    // Notifications
    const val NOTIFICATION_POST = "linkdeck.notification.post"
    const val NOTIFICATION_DISMISS = "linkdeck.notification.dismiss"
    const val NOTIFICATION_REPLY = "linkdeck.notification.reply"
    const val NOTIFICATION_CONFIG = "linkdeck.notification.config"

    // Phone / Calls / SMS
    const val PHONE_CALL = "linkdeck.phone.call"
    const val PHONE_CALL_ACTION = "linkdeck.phone.callaction"
    const val PHONE_CALL_LOG_LIST = "linkdeck.phone.calllog.list"
    const val PHONE_SMS_LIST = "linkdeck.phone.sms.list"
    const val PHONE_SMS_SEND = "linkdeck.phone.sms.send"
    const val PHONE_SMS_SENT = "linkdeck.phone.sms.sent"

    // Files
    const val FILE_SEND = "linkdeck.file.send"
    const val FILE_RECEIVED = "linkdeck.file.received"
    const val FILE_BROWSE_REQUEST = "linkdeck.file.browse.request"
    const val FILE_BROWSE_LIST = "linkdeck.file.browse.list"
    const val FILE_BROWSE_DOWNLOAD = "linkdeck.file.browse.download"

    // Status
    const val STATUS_REQUEST = "linkdeck.status.request"
    const val STATUS_PC = "linkdeck.status.pc"
    const val STATUS_PHONE = "linkdeck.status.phone"

    // Commands
    const val COMMAND_LIST = "linkdeck.command.list"
    const val COMMAND_EXECUTE = "linkdeck.command.execute"
    const val COMMAND_RESULT = "linkdeck.command.result"

    // Find Phone
    const val FIND_PHONE_RING = "linkdeck.findphone.ring"
    const val FIND_PHONE_STOP = "linkdeck.findphone.stop"

    // Screenshot
    const val SCREENSHOT_REQUEST = "linkdeck.screenshot.request"
    const val SCREENSHOT_RESULT = "linkdeck.screenshot.result"

    // Interactive screen sharing
    const val SCREEN_SHARE_REQUEST = "linkdeck.screen.request"
    const val SCREEN_SHARE_ACCEPT = "linkdeck.screen.accept"
    const val SCREEN_SHARE_REJECT = "linkdeck.screen.reject"
    const val SCREEN_SHARE_STOP = "linkdeck.screen.stop"
    const val SCREEN_SHARE_CONTROL = "linkdeck.screen.control"
    const val SCREEN_SHARE_INPUT = "linkdeck.screen.input"

    // Wake on LAN
    const val WOL_SEND = "linkdeck.wol.send"

    // Mic
    const val MIC_TOGGLE = "linkdeck.mic.toggle"
    const val MIC_STATE = "linkdeck.mic.state"

    // Lock
    const val LOCK_COMMAND = "linkdeck.lock.command"
    const val LOCK_RESULT = "linkdeck.lock.result"

    // Ping
    const val PING_REQUEST = "linkdeck.ping.request"
    const val PING_RESPONSE = "linkdeck.ping.response"
}
