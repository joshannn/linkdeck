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
import kotlinx.serialization.json.longOrNull
import kotlinx.serialization.json.put

data class PingResult(val deviceId: String, val roundTripTimeMs: Long)

/**
 * Handles explicit round-trip latency testing between Android and PC.
 */
class PingPlugin(
    private val connectionManager: ConnectionManager
) : Plugin {
    override val name: String = "ping"
    override val packetTypePrefix: String = "linkdeck.ping."

    private val _pingResultFlow = MutableSharedFlow<PingResult>(extraBufferCapacity = 8)
    val pingResultFlow: SharedFlow<PingResult> = _pingResultFlow.asSharedFlow()

    override suspend fun initialize() {
        Logger.d("PingPlugin", "Ping plugin initialized")
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        when (packet.type) {
            PacketType.PING_REQUEST -> {
                val clientTime = packet.body["timestamp"]?.jsonPrimitive?.longOrNull ?: 0L
                connection.send(Packet(
                    type = PacketType.PING_RESPONSE,
                    body = buildJsonObject {
                        put("timestamp", System.currentTimeMillis())
                        put("remoteTimestamp", clientTime)
                    }
                ))
            }

            PacketType.PING_RESPONSE -> {
                val origTime = packet.body["remoteTimestamp"]?.jsonPrimitive?.longOrNull ?: 0L
                if (origTime > 0) {
                    val rtt = System.currentTimeMillis() - origTime
                    val devId = connection.remoteDeviceId ?: ""
                    Logger.i("PingPlugin", "Ping round-trip latency with $devId: ${rtt}ms")
                    _pingResultFlow.tryEmit(PingResult(devId, rtt))
                }
            }
        }
    }

    fun sendPing(deviceId: String) {
        val body = buildJsonObject { put("timestamp", System.currentTimeMillis()) }
        connectionManager.send(deviceId, Packet(type = PacketType.PING_REQUEST, body = body))
    }

    override suspend fun shutdown() {
    }
}
