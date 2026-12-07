package com.linkdeck.protocol

import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class PacketTest {

    @Test
    fun testSerializationRoundTrip() {
        val packet = Packet.identity(
            deviceId = "dev-1234",
            deviceName = "Test Device",
            deviceType = "phone",
            plugins = listOf("media", "power", "clipboard")
        )

        val jsonString = packet.toJson()
        assertTrue(jsonString.contains("dev-1234"))
        assertTrue(jsonString.contains("Test Device"))
        assertTrue(jsonString.contains("linkdeck.identity"))

        val deserialized = Packet.fromJson(jsonString)
        assertNotNull(deserialized)
        assertEquals(PacketType.IDENTITY, deserialized?.type)
        assertEquals("dev-1234", deserialized?.body?.get("deviceId")?.toString()?.trim('"'))
        assertEquals("Test Device", deserialized?.body?.get("deviceName")?.toString()?.trim('"'))
    }

    @Test
    fun testHeartbeatFactory() {
        val now = 1731672000000L
        val ping = Packet.ping(now)
        assertEquals(PacketType.HEARTBEAT_PING, ping.type)
        assertEquals(now.toString(), ping.body["timestamp"]?.toString())

        val pong = Packet.pong(now)
        assertEquals(PacketType.HEARTBEAT_PONG, pong.type)
        assertEquals(now.toString(), pong.body["timestamp"]?.toString())
    }

    @Test
    fun testPairingFactories() {
        val req = Packet.pairRequest()
        assertEquals(PacketType.PAIR_REQUEST, req.type)

        val accept = Packet.pairAccept()
        assertEquals(PacketType.PAIR_ACCEPT, accept.type)

        val reject = Packet.pairReject("denied_by_user")
        assertEquals(PacketType.PAIR_REJECT, reject.type)
        assertEquals("denied_by_user", reject.body["reason"]?.toString()?.trim('"'))

        val unpair = Packet.pairUnpair()
        assertEquals(PacketType.PAIR_UNPAIR, unpair.type)
    }

    @Test
    fun testMalformedJsonReturnsNull() {
        assertNull(Packet.fromJson("{not-valid-json"))
        assertNull(Packet.fromJson(""))
        assertNull(Packet.fromJson("12345"))
    }

    @Test
    fun testOversizedPacketReturnsNull() {
        val bigData = "a".repeat(Packet.MAX_PACKET_SIZE + 10)
        assertNull(Packet.fromJson(bigData))
    }

    @Test
    fun testDefaultOptionalPayloadFields() {
        val packet = Packet(type = "linkdeck.test")
        assertEquals(0L, packet.payloadSize)
        assertEquals(0, packet.payloadPort)
        assertEquals("", packet.payloadChecksum)
    }
}
