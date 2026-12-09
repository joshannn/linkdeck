package com.linkdeck.plugins

import android.content.Context
import android.media.AudioManager
import android.net.Uri
import android.os.Build
import android.provider.CallLog
import android.telecom.TelecomManager
import android.telephony.SmsManager
import android.telephony.TelephonyManager
import com.linkdeck.protocol.ConnectionManager
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import com.linkdeck.util.Logger
import com.linkdeck.util.PermissionHelper
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put

/**
 * Handles incoming call alerts, call actions (mute ringer / reject), SMS thread querying, and SMS transmission.
 */
class PhonePlugin(
    private val context: Context,
    private val connectionManager: ConnectionManager
) : Plugin {
    override val name: String = "phone"
    override val packetTypePrefix: String = "linkdeck.phone."

    private val audioManager = context.getSystemService(Context.AUDIO_SERVICE) as AudioManager

    override suspend fun initialize() {
        Logger.d("PhonePlugin", "Phone plugin initialized")
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        when (packet.type) {
            PacketType.PHONE_CALL_ACTION -> {
                handleCallAction(packet)
            }
            PacketType.PHONE_CALL_LOG_LIST -> {
                sendCallLogList(connection)
            }
            PacketType.PHONE_SMS_LIST -> {
                sendSmsList(connection)
            }
            PacketType.PHONE_SMS_SEND -> {
                handleSendSms(connection, packet)
            }
        }
    }

    private fun handleCallAction(packet: Packet) {
        val action = packet.body["action"]?.jsonPrimitive?.content ?: ""
        Logger.i("PhonePlugin", "Received call action from PC: $action")

        when (action) {
            "mute" -> {
                try {
                    audioManager.ringerMode = AudioManager.RINGER_MODE_SILENT
                } catch (e: Exception) {
                    Logger.w("PhonePlugin", "Failed to mute ringer: ${e.message}")
                }
            }
            "reject" -> {
                try {
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                        val telecom = context.getSystemService(Context.TELECOM_SERVICE) as? TelecomManager
                        if (telecom != null) {
                            @Suppress("MissingPermission")
                            telecom.endCall()
                        }
                    } else {
                        audioManager.ringerMode = AudioManager.RINGER_MODE_SILENT
                    }
                } catch (e: Exception) {
                    Logger.w("PhonePlugin", "Failed to end call: ${e.message}")
                }
            }
        }
    }

    fun reportCallEvent(event: String, number: String, name: String) {
        val body = buildJsonObject {
            put("event", event)
            put("number", number)
            put("name", name)
        }
        connectionManager.broadcast(Packet(type = PacketType.PHONE_CALL, body = body))
    }

    private fun sendSmsList(connection: DeviceConnection) {
        if (!PermissionHelper.hasSmsPermissions(context)) {
            Logger.w("PhonePlugin", "Cannot query SMS: SMS permission not granted")
            connection.send(Packet(
                type = PacketType.PHONE_SMS_LIST,
                body = buildJsonObject { put("status", "error_permission_denied") }
            ))
            return
        }

        try {
            val convos = mutableListOf<JsonObject>()
            val uri = Uri.parse("content://sms")
            val cursor = context.contentResolver.query(uri, arrayOf("address", "body", "date", "type"), null, null, "date DESC LIMIT 100")

            val messageMap = mutableMapOf<String, MutableList<JsonObject>>()
            cursor?.use {
                while (it.moveToNext()) {
                    val address = it.getString(0) ?: "Unknown"
                    val text = it.getString(1) ?: ""
                    val date = it.getLong(2)
                    val type = it.getInt(3)

                    val msgObj = buildJsonObject {
                        put("text", text)
                        put("date", date)
                        put("incoming", type == android.provider.Telephony.Sms.MESSAGE_TYPE_INBOX)
                    }
                    messageMap.getOrPut(address) { mutableListOf() }.add(msgObj)
                }
            }

            messageMap.forEach { (num, msgs) ->
                convos.add(buildJsonObject {
                    put("number", num)
                    put("name", num)
                    put("messages", JsonArray(msgs))
                })
            }

            val body = buildJsonObject {
                put("status", "ok")
                put("conversations", JsonArray(convos))
            }
            connection.send(Packet(type = PacketType.PHONE_SMS_LIST, body = body))
        } catch (e: Exception) {
            Logger.e("PhonePlugin", "Error reading SMS inbox: ${e.message}", e)
        }
    }

    private fun sendCallLogList(connection: DeviceConnection) {
        if (!PermissionHelper.hasCallLogPermission(context)) {
            Logger.w("PhonePlugin", "Cannot query call history: call-log permission not granted")
            connection.send(Packet(
                type = PacketType.PHONE_CALL_LOG_LIST,
                body = buildJsonObject { put("status", "error_permission_denied") }
            ))
            return
        }

        try {
            val entries = mutableListOf<JsonObject>()
            val projection = arrayOf(
                CallLog.Calls.NUMBER,
                CallLog.Calls.CACHED_NAME,
                CallLog.Calls.TYPE,
                CallLog.Calls.DATE,
                CallLog.Calls.DURATION
            )
            context.contentResolver.query(
                CallLog.Calls.CONTENT_URI,
                projection,
                null,
                null,
                "${CallLog.Calls.DATE} DESC LIMIT 100"
            )?.use { cursor ->
                while (cursor.moveToNext()) {
                    val number = cursor.getString(0).orEmpty()
                    val name = cursor.getString(1)?.takeIf { it.isNotBlank() } ?: number.ifBlank { "Unknown caller" }
                    val type = when (cursor.getInt(2)) {
                        CallLog.Calls.INCOMING_TYPE -> "incoming"
                        CallLog.Calls.OUTGOING_TYPE -> "outgoing"
                        CallLog.Calls.MISSED_TYPE -> "missed"
                        CallLog.Calls.REJECTED_TYPE -> "rejected"
                        CallLog.Calls.BLOCKED_TYPE -> "blocked"
                        CallLog.Calls.VOICEMAIL_TYPE -> "voicemail"
                        else -> "other"
                    }
                    entries += buildJsonObject {
                        put("number", number)
                        put("name", name)
                        put("type", type)
                        put("date", cursor.getLong(3))
                        put("durationSeconds", cursor.getLong(4))
                    }
                }
            }

            connection.send(Packet(
                type = PacketType.PHONE_CALL_LOG_LIST,
                body = buildJsonObject {
                    put("status", "ok")
                    put("calls", JsonArray(entries))
                }
            ))
        } catch (e: Exception) {
            Logger.e("PhonePlugin", "Error reading call history: ${e.message}", e)
            connection.send(Packet(
                type = PacketType.PHONE_CALL_LOG_LIST,
                body = buildJsonObject { put("status", "error_read_failed") }
            ))
        }
    }

    private fun handleSendSms(connection: DeviceConnection, packet: Packet) {
        if (!PermissionHelper.hasSmsPermissions(context)) {
            connection.send(Packet(
                type = PacketType.PHONE_SMS_SENT,
                body = buildJsonObject {
                    put("number", packet.body["number"]?.jsonPrimitive?.content ?: "")
                    put("status", "error_permission_denied")
                }
            ))
            return
        }

        val number = packet.body["number"]?.jsonPrimitive?.content ?: return
        val text = packet.body["text"]?.jsonPrimitive?.content ?: return

        try {
            val smsManager = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                context.getSystemService(SmsManager::class.java)
            } else {
                @Suppress("DEPRECATION")
                SmsManager.getDefault()
            }

            smsManager.sendTextMessage(number, null, text, null, null)
            Logger.i("PhonePlugin", "SMS sent to $number")

            connection.send(Packet(
                type = PacketType.PHONE_SMS_SENT,
                body = buildJsonObject {
                    put("number", number)
                    put("status", "sent")
                }
            ))
        } catch (e: Exception) {
            Logger.e("PhonePlugin", "Failed to send SMS to $number: ${e.message}", e)
            connection.send(Packet(
                type = PacketType.PHONE_SMS_SENT,
                body = buildJsonObject {
                    put("number", number)
                    put("status", "error_${e.message}")
                }
            ))
        }
    }

    override suspend fun shutdown() {
    }
}
