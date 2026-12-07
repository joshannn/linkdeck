package com.linkdeck.plugins

import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.Packet
import com.linkdeck.util.Logger
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress

/**
 * Handles sending Wake-on-LAN magic packets over the local Wi-Fi broadcast address.
 */
class WolPlugin : Plugin {
    override val name: String = "wol"
    override val packetTypePrefix: String = "linkdeck.wol."

    override suspend fun initialize() {
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
    }

    suspend fun sendWakeOnLan(macAddress: String) = withContext(Dispatchers.IO) {
        try {
            val cleanMac = macAddress.replace(":", "").replace("-", "").trim()
            if (cleanMac.length != 12) {
                Logger.w("WolPlugin", "Invalid MAC address format: $macAddress")
                return@withContext
            }

            val macBytes = ByteArray(6)
            for (i in 0 until 6) {
                macBytes[i] = cleanMac.substring(i * 2, i * 2 + 2).toInt(16).toByte()
            }

            // Magic packet: 6 bytes of 0xFF followed by 16 repetitions of MAC
            val bytes = ByteArray(6 + 16 * 6)
            for (i in 0 until 6) bytes[i] = 0xFF.toByte()
            for (i in 0 until 16) {
                System.arraycopy(macBytes, 0, bytes, 6 + i * 6, 6)
            }

            val socket = DatagramSocket()
            socket.broadcast = true
            val broadcastAddr = InetAddress.getByName("255.255.255.255")
            socket.send(DatagramPacket(bytes, bytes.size, broadcastAddr, 9))
            socket.send(DatagramPacket(bytes, bytes.size, broadcastAddr, 7))
            socket.close()

            Logger.i("WolPlugin", "Broadcast WoL magic packet for $macAddress")
        } catch (e: Exception) {
            Logger.e("WolPlugin", "Failed to send WoL packet: ${e.message}", e)
        }
    }

    override suspend fun shutdown() {
    }
}
