package com.linkdeck.plugins

import com.linkdeck.protocol.Packet
import java.io.DataInputStream
import java.io.File
import kotlinx.serialization.json.jsonPrimitive
import org.junit.Assert.*
import org.junit.Test

class MirrorTest {
    private fun fixture(name: String) = generateSequence(File("").absoluteFile) { it.parentFile }
        .map { File(it, "docs/fixtures/$name") }.first { it.isFile }

    @Test fun phoneWritesDesktopAudioFixture() {
        val bytes = java.io.ByteArrayOutputStream()
        val out = java.io.DataOutputStream(bytes)
        PhonePlayback.header(out)
        PhonePlayback.block(out, 1_000_000L, byteArrayOf(0, -128, -1, 127, 0, 0, 0, 64), 8)
        assertEquals(fixture("mirror-audio.hex").readText().trim(), bytes.toByteArray().joinToString("") { "%02x".format(it) })
        assertThrows(IllegalArgumentException::class.java) { PhonePlayback.block(out, 0, ByteArray(8), 6) }
        assertThrows(IllegalArgumentException::class.java) { PhonePlayback.block(out, 0, ByteArray(8), 12) }
    }

    @Test fun landscapeAndPortraitMarginsDoNotClick() {
        assertNull(MirrorGeometry.normalize(40f, 20f, 1000, 800, 400, 800, false))
        assertNull(MirrorGeometry.normalize(40f, 20f, 800, 1000, 800, 400, false))
        assertNull(MirrorGeometry.normalize(Float.NaN, 0f, 1000, 800, 400, 800, false))
        assertEquals(.5f to .25f, MirrorGeometry.normalize(500f, 200f, 1000, 800, 400, 800, false))
        assertEquals(1f to 1f, MirrorGeometry.normalize(990f, 820f, 1000, 800, 400, 800, true))
    }

    @Test fun finalPixelIsReachableButAdjacentMarginIsNot() {
        assertEquals(1f to 1f, MirrorGeometry.normalize(699f, 799f, 1000, 800, 400, 800, false))
        assertNull(MirrorGeometry.normalize(700f, 799f, 1000, 800, 400, 800, false))
        assertEquals(0f to 0f, MirrorGeometry.normalize(301f, 0f, 1001, 800, 400, 800, false))
    }

    @Test fun pacingSkipsExtraWaitUnderLoadAndRecoversSlowly() {
        val pace = MirrorPacing()
        assertEquals(10L, pace.afterFrame(6, 1000))
        assertEquals(0L, pace.afterFrame(25, 1000))
        assertEquals(58, pace.quality)
        repeat(30) { pace.afterFrame(8, 180000) }
        assertEquals(40, pace.quality)
        repeat(44) { pace.afterFrame(10, 50000) }
        assertEquals(40, pace.quality)
        pace.afterFrame(10, 50000)
        assertEquals(43, pace.quality)
        repeat(500) { pace.afterFrame(10, 50000) }
        assertEquals(58, pace.quality)
    }

    @Test fun longLegacyGestureKeepsEndpoints() {
        val path = MirrorGeometry.sample((0..600).toList())
        assertEquals(80, path.size)
        assertEquals(0, path.first())
        assertEquals(600, path.last())
        assertEquals(listOf(1), MirrorGeometry.sample(listOf(1)))
    }

    @Test fun optionalExtensionsMatchDesktop() {
        val packets = fixture("mirror.ndjson").readLines().map { checkNotNull(Packet.fromJson(it)).body }
        assertNull(packets[0]["audioTicket"])
        assertEquals(32, packets[1]["audioTicket"]!!.jsonPrimitive.content.length)
        assertEquals(packets[2]["pointerSession"], packets[3]["session"])
        assertEquals("600", packets[4]["durationMs"]!!.jsonPrimitive.content)
    }

    @Test fun readsDesktopAudioAndRejectsInvalidLengths() {
        val bytes = fixture("mirror-audio.hex").readText().trim().chunked(2).map { it.toInt(16).toByte() }.toByteArray()
        val input = DataInputStream(bytes.inputStream())
        assertEquals(48000, MirrorTiming.readRate(input))
        assertEquals(1000000L, input.readLong())
        assertEquals(8, MirrorTiming.blockSize(input.readInt()))
        assertArrayEquals(byteArrayOf(0, -128, -1, 127, 0, 0, 0, 64), input.readBytes())
        for (n in listOf(-4, 0, 1, 38404)) assertTrue(runCatching { MirrorTiming.blockSize(n) }.isFailure)
        assertTrue(runCatching { MirrorTiming.readRate(DataInputStream(ByteArray(8).inputStream())) }.isFailure)
    }

    @Test fun stalePacketsAreSkippedAndLivePlaybackRecovers() {
        val timing = MirrorTiming()
        assertTrue(timing.fresh(1000000, 40000000))
        assertFalse(timing.fresh(1020000, 40200000))
        assertFalse(timing.fresh(1000000, 40200000))
        assertTrue(timing.fresh(1200000, 40210000))
        assertTrue(timing.fresh(8000000, 48000000))
    }

    @Test fun thirtyMinutesOfSmallClockDriftDoesNotCausePermanentDrops() {
        val timing = MirrorTiming()
        for (packet in 0L..90000L) {
            assertTrue(timing.fresh(packet * 20000, 40000000 + packet * 20003))
        }
    }
}
