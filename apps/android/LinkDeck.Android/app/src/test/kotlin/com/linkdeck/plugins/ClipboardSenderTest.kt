package com.linkdeck.plugins

import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import kotlinx.serialization.json.jsonPrimitive
import org.junit.Assert.assertEquals
import org.junit.Assert.assertSame
import org.junit.Assert.assertTrue
import org.junit.Test

class ClipboardSenderTest {
    private val a = Any()
    private val b = Any()
    private val peers = mutableMapOf("A" to a, "B" to b)
    private val queued = mutableListOf<Pair<Any, Packet>>()
    private val clip = ClipboardText("sample", 10)
    private var focused = true
    private var allowed = true
    private var accepting = true
    private var now = 0L
    private val sender = ClipboardSender(
        foreground = { focused },
        current = { peers[it] },
        permitted = { allowed },
        enqueue = { peer, packet ->
            if (accepting) queued.add(peer to packet)
            accepting
        },
        now = { now }
    )

    @Test fun sendsOnlyToChosenPeerWithExistingTextFormat() {
        assertEquals(ClipboardResult.QUEUED, sender.send("B", b) { clip })
        val (peer, packet) = queued.single()
        assertSame(b, peer)
        assertEquals(PacketType.CLIPBOARD_CONTENT, packet.type)
        assertEquals("sample", packet.body["text"]?.jsonPrimitive?.content)
        assertEquals("false", packet.body["isImage"]?.jsonPrimitive?.content)
    }

    @Test fun inactiveOrDeniedCannotRead() {
        focused = false
        assertEquals(ClipboardResult.INACTIVE, sender.send("A", a) { error("read") })
        focused = true
        allowed = false
        assertEquals(ClipboardResult.DENIED, sender.send("A", a) { error("read") })
        assertTrue(queued.isEmpty())
    }

    @Test fun offlineDoesNotFallBackAndReconnectRequiresFreshSelection() {
        peers.remove("A")
        assertEquals(ClipboardResult.OFFLINE, sender.send("A", null) { error("read") })
        assertEquals(ClipboardResult.OFFLINE, sender.send("A", a) { error("read") })
        val fresh = Any()
        peers["A"] = fresh
        assertEquals(ClipboardResult.OFFLINE, sender.send("A", a) { error("read") })
        assertEquals(ClipboardResult.QUEUED, sender.send("A", fresh) { clip })
        assertSame(fresh, queued.single().first)
    }

    @Test fun rechecksFocusPermissionAndConnectionAfterReading() {
        assertEquals(ClipboardResult.INACTIVE, sender.send("A", a) { focused = false; clip })
        focused = true
        assertEquals(ClipboardResult.DENIED, sender.send("A", a) { allowed = false; clip })
        allowed = true
        assertEquals(ClipboardResult.OFFLINE, sender.send("A", a) { peers["A"] = Any(); clip })
        assertTrue(queued.isEmpty())
    }

    @Test fun failedQueueAllowsImmediateRetry() {
        accepting = false
        assertEquals(ClipboardResult.FAILED, sender.send("A", a) { clip })
        accepting = true
        assertEquals(ClipboardResult.QUEUED, sender.send("A", a) { clip })
        assertEquals(1, queued.size)
    }

    @Test fun duplicateSuppressionIsPerSessionAndAllowsDeliberateResend() {
        assertEquals(ClipboardResult.QUEUED, sender.send("A", a) { clip })
        assertEquals(ClipboardResult.DUPLICATE, sender.send("A", a) { clip })
        assertEquals(ClipboardResult.QUEUED, sender.send("B", b) { clip })
        now += 1_000
        assertEquals(ClipboardResult.DUPLICATE, sender.send("A", a, ClipboardSource.AUTO) { clip })
        assertEquals(ClipboardResult.QUEUED, sender.send("A", a) { clip })
        assertEquals(ClipboardResult.QUEUED, sender.send("A", a, ClipboardSource.AUTO) { clip.copy(timestamp = 11) })
        assertEquals(listOf(a, b, a, a), queued.map { it.first })
    }

    @Test fun resumeCannotBroadcastTargetedClipboardToAnotherPcEvenOnFailure() {
        accepting = false
        assertEquals(ClipboardResult.FAILED, sender.send("A", a) { clip })
        accepting = true
        now += 5_000
        assertEquals(ClipboardResult.DUPLICATE, sender.send("B", b, ClipboardSource.AUTO) { clip })
        assertEquals(ClipboardResult.QUEUED, sender.send("A", a) { clip })
        assertEquals(ClipboardResult.DUPLICATE, sender.send("B", b, ClipboardSource.AUTO) { clip })
        assertSame(a, queued.single().first)
    }

    @Test fun automaticListenerAndResumeOnlyQueueOncePerPeer() {
        assertEquals(ClipboardResult.QUEUED, sender.send("A", a, ClipboardSource.AUTO) { clip })
        now += 5_000
        assertEquals(ClipboardResult.DUPLICATE, sender.send("A", a, ClipboardSource.AUTO) { clip })
        assertEquals(ClipboardResult.QUEUED, sender.send("B", b, ClipboardSource.AUTO) { clip })
        assertEquals(listOf(a, b), queued.map { it.first })
    }

    @Test fun emptySensitiveAndOversizeTextNeverEnterQueue() {
        assertEquals(ClipboardResult.EMPTY, sender.send("A", a) { null })
        assertEquals(ClipboardResult.EMPTY, sender.send("A", a) { clip.copy(text = "") })
        assertEquals(ClipboardResult.SENSITIVE, sender.send("A", a) { clip.copy(sensitive = true) })
        assertEquals(ClipboardResult.TOO_LARGE, sender.send("A", a) {
            clip.copy(text = "文".repeat(Packet.MAX_PACKET_SIZE / 2))
        })
        assertTrue(queued.isEmpty())
    }
}
