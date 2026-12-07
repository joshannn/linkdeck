package com.linkdeck.plugins

import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.Packet

/**
 * Common interface for all LinkDeck Android feature plugins.
 */
interface Plugin {
    val name: String
    val packetTypePrefix: String

    suspend fun initialize()
    suspend fun handlePacket(connection: DeviceConnection, packet: Packet)
    suspend fun shutdown()
}
