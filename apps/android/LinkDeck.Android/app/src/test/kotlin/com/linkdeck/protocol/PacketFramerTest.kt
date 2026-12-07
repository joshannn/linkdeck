package com.linkdeck.protocol

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.nio.charset.StandardCharsets

class PacketFramerTest {

    @Test
    fun testWritePacketOutputsNewline() {
        val out = ByteArrayOutputStream()
        val inStream = ByteArrayInputStream(ByteArray(0))
        val framer = PacketFramer(inStream, out)

        val packet = Packet.ping(123456L)
        framer.writePacket(packet)

        val written = out.toString("UTF-8")
        assert(written.endsWith("\n"))
        val parsed = Packet.fromJson(written.trim())
        assertNotNull(parsed)
        assertEquals(PacketType.HEARTBEAT_PING, parsed?.type)
    }

    @Test
    fun testReadSinglePacket() {
        val json = Packet.ping(999L).toJson() + "\n"
        val inStream = ByteArrayInputStream(json.toByteArray(StandardCharsets.UTF_8))
        val out = ByteArrayOutputStream()
        val framer = PacketFramer(inStream, out)

        val read = framer.readPacket()
        assertNotNull(read)
        assertEquals(PacketType.HEARTBEAT_PING, read?.type)

        // Next read should return null (EOF)
        assertNull(framer.readPacket())
    }

    @Test
    fun testReadMultiplePackets() {
        val p1 = Packet.ping(100L).toJson() + "\n"
        val p2 = Packet.pong(100L).toJson() + "\n"
        val inStream = ByteArrayInputStream((p1 + p2).toByteArray(StandardCharsets.UTF_8))
        val out = ByteArrayOutputStream()
        val framer = PacketFramer(inStream, out)

        val r1 = framer.readPacket()
        val r2 = framer.readPacket()
        val r3 = framer.readPacket()

        assertNotNull(r1)
        assertEquals(PacketType.HEARTBEAT_PING, r1?.type)
        assertNotNull(r2)
        assertEquals(PacketType.HEARTBEAT_PONG, r2?.type)
        assertNull(r3)
    }

    @Test
    fun testSkipsBlankLinesAndMalformedLines() {
        val bad = "\n\n{invalid json}\n" + Packet.ping(1L).toJson() + "\n\n"
        val inStream = ByteArrayInputStream(bad.toByteArray(StandardCharsets.UTF_8))
        val out = ByteArrayOutputStream()
        val framer = PacketFramer(inStream, out)

        val read = framer.readPacket()
        assertNotNull(read)
        assertEquals(PacketType.HEARTBEAT_PING, read?.type)
        assertNull(framer.readPacket())
    }
}
