package com.linkdeck.plugins

import com.linkdeck.protocol.ConnectionManager
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import com.linkdeck.util.Logger
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put

data class PowerAck(val action: String, val status: String, val message: String)

/**
 * Handles sending power commands to paired PC (shutdown, restart, sleep, hibernate, lock, signout)
 * with optional delay timer and cancellation.
 */
class PowerPlugin(
    private val connectionManager: ConnectionManager
) : Plugin {
    override val name: String = "power"
    override val packetTypePrefix: String = "linkdeck.power."

    private val _powerAckFlow = MutableSharedFlow<PowerAck>(extraBufferCapacity = 8)
    val powerAckFlow: SharedFlow<PowerAck> = _powerAckFlow.asSharedFlow()

    override suspend fun initialize() {
        Logger.d("PowerPlugin", "Power plugin initialized")
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        if (packet.type == PacketType.POWER_ACK) {
            val body = packet.body
            val action = body["action"]?.jsonPrimitive?.content ?: ""
            val status = body["status"]?.jsonPrimitive?.content ?: ""
            val message = body["message"]?.jsonPrimitive?.content ?: ""

            Logger.i("PowerPlugin", "Power command ack: $action -> $status ($message)")
            _powerAckFlow.tryEmit(PowerAck(action, status, message))
        }
    }

    fun sendPowerCommand(deviceId: String, action: String, delaySeconds: Int = 0) {
        val body = buildJsonObject {
            put("action", action)
            put("delay", delaySeconds)
            put("cancel", false)
        }
        connectionManager.send(deviceId, Packet(type = PacketType.POWER_COMMAND, body = body))
        Logger.i("PowerPlugin", "Sent power command: $action (delay: ${delaySeconds}s) to $deviceId")
    }

    fun cancelScheduledPower(deviceId: String) {
        val body = buildJsonObject {
            put("action", "cancel")
            put("delay", 0)
            put("cancel", true)
        }
        connectionManager.send(deviceId, Packet(type = PacketType.POWER_COMMAND, body = body))
        Logger.i("PowerPlugin", "Sent cancel scheduled power to $deviceId")
    }

    override suspend fun shutdown() {
    }
}
