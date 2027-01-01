package com.linkdeck.protocol

import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.*
import java.nio.ByteBuffer
import java.security.MessageDigest

class ResumeCacheTest {
    @get:Rule val folder = TemporaryFolder()
    private val dir get() = File(folder.root, "partial")
    private val target get() = File(folder.root, "received")
    private val data = ByteArray(85001) { it.toByte() }
    private val cut = 37655
    private fun sha(bytes: ByteArray) = MessageDigest.getInstance("SHA-256").digest(bytes)
    private val hash = sha(data).joinToString("") { "%02x".format(it) }
    private val reply = ByteArrayOutputStream()
    private val offset get() = ByteBuffer.wrap(reply.toByteArray()).long

    private fun receive(wire: ByteArray, id: String = "a", pin: String = "abc", file: String = "f",
                        digest: String = hash, cancelled: Boolean = false) {
        reply.reset()
        ResumeCache(dir).receive(wire.inputStream(), reply, target, id, pin, file, data.size.toLong(),
            digest, { true }, { cancelled }, {})
    }

    private fun interrupt() {
        assertThrows(IllegalStateException::class.java) { receive(data.copyOf(cut)) }
        assertFalse(target.exists())
        assertEquals(0L, offset)
    }

    @Test fun restartUsesNetworkOrderAndOnlyTransmitsDigestAndTail() {
        interrupt()
        val wire = ByteArrayOutputStream()
        VerifiedPayload.copy(data.inputStream(), wire, data.size.toLong(), hash, { true }, {}, cut.toLong())
        assertArrayEquals(sha(data.copyOf(cut)) + data.copyOfRange(cut, data.size), wire.toByteArray())
        receive(wire.toByteArray())
        assertEquals(cut.toLong(), offset)
        assertArrayEquals(data, target.readBytes())
        assertTrue(dir.listFiles()!!.isEmpty())
    }

    @Test fun changedPeerPinNameOrSourceCannotReuseCheckpoint() {
        interrupt()
        for ((id, pin, file, checksum) in listOf(listOf("b","abc","f",hash), listOf("a","def","f",hash),
            listOf("a","abc","g",hash), listOf("a","abc","f","0".repeat(64)))) {
            assertThrows(IllegalStateException::class.java) { receive(byteArrayOf(), id, pin, file, checksum) }
            assertEquals(0L, offset)
        }
    }

    @Test fun badPrefixResetsRatherThanCommitting() {
        interrupt()
        assertThrows(IllegalStateException::class.java) { receive(ByteArray(32)) }
        assertFalse(target.exists())
        receive(data)
        assertEquals(0L, offset)
    }

    @Test fun permissionLossExpiryAndCancellationDiscardPartial() {
        interrupt()
        ResumeCache(dir).prune(emptySet())
        assertTrue(dir.listFiles()!!.isEmpty())
        interrupt()
        val saved = dir.listFiles()!!.single()
        ResumeCache(dir) { saved.lastModified() + ResumeCache.TTL }.prune()
        assertFalse(saved.exists())
        assertThrows(IllegalStateException::class.java) { receive(data.copyOf(cut), cancelled = true) }
        assertTrue(dir.listFiles()!!.isEmpty())
    }

    @Test fun invalidOffsetRejectedBeforeAnyNetworkData() {
        val output = ByteArrayOutputStream()
        assertThrows(IllegalArgumentException::class.java) {
            VerifiedPayload.copy(data.inputStream(), output, data.size.toLong(), hash, { true }, {}, -1)
        }
        assertEquals(0, output.size())
    }
}
