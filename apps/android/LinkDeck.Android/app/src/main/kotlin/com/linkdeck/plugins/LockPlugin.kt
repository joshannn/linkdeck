package com.linkdeck.plugins

import android.app.admin.DevicePolicyManager
import android.content.ComponentName
import android.content.Context
import com.linkdeck.protocol.ConnectionManager
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import com.linkdeck.service.LinkDeckDeviceAdminReceiver
import com.linkdeck.util.Logger
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put

/**
 * Handles locking the Android phone when requested by the paired PC.
 * Requires Device Administrator permission explicitly granted by the user.
 */
class LockPlugin(
    private val context: Context,
    private val connectionManager: ConnectionManager
) : Plugin {
    override val name: String = "lock"
    override val packetTypePrefix: String = "linkdeck.lock."

    private val dpm = context.getSystemService(Context.DEVICE_POLICY_SERVICE) as? DevicePolicyManager
    private val adminComponent = ComponentName(context, LinkDeckDeviceAdminReceiver::class.java)

    override suspend fun initialize() {
        Logger.d("LockPlugin", "Lock plugin initialized")
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        if (packet.type == PacketType.LOCK_COMMAND) {
            handleLockCommand(connection)
        }
    }

    private fun handleLockCommand(connection: DeviceConnection) {
        val isAdmin = dpm?.isAdminActive(adminComponent) ?: false
        if (!isAdmin) {
            Logger.w("LockPlugin", "Lock command received but device admin is not active")
            connection.send(Packet(
                type = PacketType.LOCK_RESULT,
                body = buildJsonObject { put("status", "not_admin") }
            ))
            return
        }

        try {
            dpm?.lockNow()
            Logger.i("LockPlugin", "Device locked successfully via remote command")
            connection.send(Packet(
                type = PacketType.LOCK_RESULT,
                body = buildJsonObject { put("status", "ok") }
            ))
        } catch (e: Exception) {
            Logger.e("LockPlugin", "Failed to lock device: ${e.message}", e)
            connection.send(Packet(
                type = PacketType.LOCK_RESULT,
                body = buildJsonObject { put("status", "failed") }
            ))
        }
    }

    override suspend fun shutdown() {
    }
}
