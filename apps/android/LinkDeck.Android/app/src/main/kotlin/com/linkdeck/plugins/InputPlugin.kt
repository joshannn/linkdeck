package com.linkdeck.plugins

import com.linkdeck.protocol.ConnectionManager
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import com.linkdeck.util.Logger
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put

/**
 * Handles sending remote touchpad movements, mouse clicks, keyboard input, and presentation commands to PC.
 */
class InputPlugin(
    private val connectionManager: ConnectionManager
) : Plugin {
    override val name: String = "input"
    override val packetTypePrefix: String = "linkdeck.input."

    override suspend fun initialize() {
        Logger.d("InputPlugin", "Input plugin initialized")
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        // Phone sends input packets to PC, does not receive them
    }

    // --- Touchpad & Mouse ---

    fun sendMouseMove(deviceId: String, dx: Int, dy: Int) {
        val body = buildJsonObject {
            put("action", "move")
            put("dx", dx)
            put("dy", dy)
        }
        connectionManager.send(deviceId, Packet(type = PacketType.INPUT_MOUSE, body = body))
    }

    fun sendMouseClick(deviceId: String, isRightClick: Boolean = false) {
        val body = buildJsonObject {
            put("action", if (isRightClick) "rightclick" else "click")
        }
        connectionManager.send(deviceId, Packet(type = PacketType.INPUT_MOUSE, body = body))
    }

    fun sendMouseScroll(deviceId: String, delta: Int) {
        val body = buildJsonObject {
            put("action", "scroll")
            put("scrollDelta", delta)
        }
        connectionManager.send(deviceId, Packet(type = PacketType.INPUT_MOUSE, body = body))
    }

    fun sendMouseDown(deviceId: String, isRight: Boolean = false): Boolean {
        val body = buildJsonObject {
            put("action", "mousedown")
            put("right", isRight)
        }
        return connectionManager.send(deviceId, Packet(type = PacketType.INPUT_MOUSE, body = body))
    }

    fun sendMouseUp(deviceId: String, isRight: Boolean = false) {
        val body = buildJsonObject {
            put("action", "mouseup")
            put("right", isRight)
        }
        connectionManager.send(deviceId, Packet(type = PacketType.INPUT_MOUSE, body = body))
    }

    // --- Keyboard ---

    fun sendText(deviceId: String, text: String): Boolean {
        val body = buildJsonObject {
            put("action", "type")
            put("text", text)
        }
        return connectionManager.send(deviceId, Packet(type = PacketType.INPUT_KEYBOARD, body = body))
    }

    fun placeWindow(deviceId: String, left: Boolean): Boolean {
        val body = buildJsonObject {
            put("action", "place")
            put("side", if (left) "left" else "right")
        }
        return connectionManager.send(deviceId, Packet(type = PacketType.INPUT_KEYBOARD, body = body))
    }

    fun sendSpecialKey(deviceId: String, key: String): Boolean {
        val body = buildJsonObject {
            put("action", "key")
            put("key", key)
        }
        return connectionManager.send(deviceId, Packet(type = PacketType.INPUT_KEYBOARD, body = body))
    }

    fun sendKeyCombo(deviceId: String, key: String, modifiers: List<String>): Boolean {
        val body = buildJsonObject {
            put("action", "combo")
            put("key", key)
            put("modifiers", JsonArray(modifiers.map { JsonPrimitive(it) }))
        }
        return connectionManager.send(deviceId, Packet(type = PacketType.INPUT_KEYBOARD, body = body))
    }

    // --- Presentation Remote ---

    fun sendPresentationNext(deviceId: String) {
        val body = buildJsonObject { put("action", "next") }
        connectionManager.send(deviceId, Packet(type = PacketType.INPUT_PRESENTATION, body = body))
    }

    fun sendPresentationPrevious(deviceId: String) {
        val body = buildJsonObject { put("action", "previous") }
        connectionManager.send(deviceId, Packet(type = PacketType.INPUT_PRESENTATION, body = body))
    }

    fun sendPresentationBlank(deviceId: String) {
        val body = buildJsonObject { put("action", "blank") }
        connectionManager.send(deviceId, Packet(type = PacketType.INPUT_PRESENTATION, body = body))
    }

    fun sendPresentationStart(deviceId: String) {
        val body = buildJsonObject { put("action", "start") }
        connectionManager.send(deviceId, Packet(type = PacketType.INPUT_PRESENTATION, body = body))
    }

    override suspend fun shutdown() {
    }
}
