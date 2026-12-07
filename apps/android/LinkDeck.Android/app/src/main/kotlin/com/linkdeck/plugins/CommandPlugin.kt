package com.linkdeck.plugins

import com.linkdeck.protocol.ConnectionManager
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import com.linkdeck.util.Logger
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put

data class PcCommand(val id: String, val name: String, val description: String)
data class PcCommandResult(val id: String, val status: String, val output: String)

/**
 * Handles querying and executing predefined PC commands from Android.
 */
class CommandPlugin(
    private val connectionManager: ConnectionManager
) : Plugin {
    override val name: String = "command"
    override val packetTypePrefix: String = "linkdeck.command."

    private val _commandsFlow = MutableStateFlow<List<PcCommand>>(emptyList())
    val commandsFlow: StateFlow<List<PcCommand>> = _commandsFlow.asStateFlow()

    private val _commandResultFlow = MutableSharedFlow<PcCommandResult>(extraBufferCapacity = 8)
    val commandResultFlow: SharedFlow<PcCommandResult> = _commandResultFlow.asSharedFlow()

    override suspend fun initialize() {
        Logger.d("CommandPlugin", "Command plugin initialized")
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        when (packet.type) {
            PacketType.COMMAND_LIST -> {
                val list = mutableListOf<PcCommand>()
                packet.body["commands"]?.jsonArray?.forEach { el ->
                    if (el is JsonObject) {
                        val id = el["id"]?.jsonPrimitive?.content ?: ""
                        val name = el["name"]?.jsonPrimitive?.content ?: ""
                        val desc = el["description"]?.jsonPrimitive?.content ?: ""
                        list.add(PcCommand(id, name, desc))
                    }
                }
                _commandsFlow.value = list
                Logger.i("CommandPlugin", "Received ${list.size} pre-defined commands from PC")
            }

            PacketType.COMMAND_RESULT -> {
                val id = packet.body["id"]?.jsonPrimitive?.content ?: ""
                val status = packet.body["status"]?.jsonPrimitive?.content ?: ""
                val output = packet.body["output"]?.jsonPrimitive?.content ?: ""
                _commandResultFlow.tryEmit(PcCommandResult(id, status, output))
                Logger.i("CommandPlugin", "Command result for $id: $status")
            }
        }
    }

    fun requestCommandList(deviceId: String) {
        connectionManager.send(deviceId, Packet(type = PacketType.COMMAND_LIST))
    }

    fun executeCommand(deviceId: String, commandId: String) {
        val body = buildJsonObject { put("id", commandId) }
        connectionManager.send(deviceId, Packet(type = PacketType.COMMAND_EXECUTE, body = body))
        Logger.i("CommandPlugin", "Dispatched command execution $commandId to $deviceId")
    }

    override suspend fun shutdown() {
        _commandsFlow.value = emptyList()
    }
}
