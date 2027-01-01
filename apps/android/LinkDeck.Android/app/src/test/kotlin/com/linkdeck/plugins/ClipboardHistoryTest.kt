package com.linkdeck.plugins

import org.junit.Assert.*
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import java.io.File
import org.junit.Test

class ClipboardHistoryTest {
    private var now = 0L
    private val history = ClipboardHistory { now }
    private fun add(text: String, id: String = "a", fp: String = "ABC", current: Boolean = true) =
        history.record(id, fp, AndroidClipboardItem(text, 0, id == "b")) { current }

    @Test fun isolateBothDirectionsAndForgetEvenIfSameCertificateReturns() {
        add("one")
        add("two", "b")
        add("three", fp = "def")
        add("stale", current = false)
        assertEquals("one", history.read("a", "abc").single().text)
        history.clear("a", "ABC")
        assertTrue(history.read("a", "abc").isEmpty())
        assertTrue(history.read("b", "abc").single().isFromPc)
        assertEquals("three", history.read("a", "DEF").single().text)
        add("new")
        assertEquals("new", history.read("a", "abc").single().text)
        history.clearAll()
        assertTrue(history.read("b", "abc").isEmpty())
    }

    @Test fun oldPeersAndWrongSessionsNeverConfirmDelivery() {
        val path = generateSequence(File("").absoluteFile) { it.parentFile }
            .map { File(it, "docs/fixtures/clipboard.ndjson") }.first { it.isFile }
        val packets = path.readLines().map { checkNotNull(Packet.fromJson(it)) }
        assertNull(packets.first().clipboardReceipt())
        val receipt = checkNotNull(packets[1].clipboardReceipt())
        assertEquals(PacketType.CLIPBOARD_RECEIVED, packets[2].type)
        assertEquals(receipt, packets[2].clipboardReceipt())
        val session = Any()
        history.record("a", "abc", AndroidClipboardItem("fixture", 0L, false, receipt, session)) { true }
        history.confirm("a", "abc", Any(), receipt)
        history.confirm("a", "other", session, receipt)
        history.confirm("a", "abc", session, "wrong")
        assertFalse(history.read("a", "abc").single().delivered)
        history.confirm("a", "abc", session, receipt)
        assertTrue(history.read("a", "abc").single().delivered)
    }

    @Test fun pngHeadersAndCompressedSizeAreBounded() {
        val bytes = ByteArray(33)
        byteArrayOf(-119, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82).copyInto(bytes)
        bytes[19] = 1
        bytes[23] = 1
        assertArrayEquals(bytes, ClipboardImage.read(bytes.inputStream()))
        assertThrows(IllegalArgumentException::class.java) {
            ClipboardImage.read(bytes.copyOf(ClipboardImage.MAX_BYTES + 1).inputStream())
        }
        bytes[16] = 1
        assertThrows(IllegalArgumentException::class.java) { ClipboardImage.read(bytes.inputStream()) }
        assertThrows(IllegalArgumentException::class.java) { ClipboardImage.read("text".byteInputStream()) }
    }

    @Test fun independentLimitAndNewestFirst() {
        add("other", "b")
        repeat(33) { add(it.toString()) }
        assertEquals((32 downTo 3).map { it.toString() }, history.read("a", "abc").map { it.text })
        assertEquals("other", history.read("b", "abc").single().text)
    }

    @Test fun expiresAtBoundaryEvenBeforeCleanupAndSignalsUi() {
        add("old")
        now = ClipboardHistory.TTL - 1
        add("fresh")
        assertEquals(2, history.read("a", "abc").size)
        now++
        assertEquals("fresh", history.read("a", "abc").single().text)
        val revision = history.revision.value
        history.expire()
        assertTrue(history.revision.value > revision)
    }
}
