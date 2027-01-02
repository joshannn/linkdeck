package com.linkdeck.plugins

import com.linkdeck.protocol.ConnectionManager
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import com.linkdeck.util.Logger
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonPrimitive

/**
 * Handles PC microphone mute toggle and status display on Android.
 */
class MicPlugin(
    private val connectionManager: ConnectionManager
) : Plugin {
    override val name: String = "mic"
    override val packetTypePrefix: String = "linkdeck.mic."

    private val _states = MutableStateFlow<Map<DeviceConnection, Boolean>>(emptyMap())
    val states = _states.asStateFlow()

    override suspend fun initialize() {
        Logger.d("MicPlugin", "Mic plugin initialized")
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        if (packet.type == PacketType.MIC_STATE) {
            val muted = packet.body["muted"]?.jsonPrimitive?.booleanOrNull ?: false
            val connected = connectionManager.activeConnections.value.values
            if (connection in connected) _states.value = _states.value.filterKeys { it in connected } + (connection to muted)
            Logger.i("MicPlugin", "PC microphone mute state updated: $muted")
        }
    }

    fun togglePcMic(deviceId: String): Boolean {
        return connectionManager.send(deviceId, Packet(type = PacketType.MIC_TOGGLE, body = buildJsonObject { }))
    }

    override suspend fun shutdown() {
        _states.value = emptyMap()
    }
}
