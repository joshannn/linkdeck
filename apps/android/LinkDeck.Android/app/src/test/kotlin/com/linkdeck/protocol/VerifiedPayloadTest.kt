package com.linkdeck.protocol

import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.security.MessageDigest

class VerifiedPayloadTest {
    @get:Rule val folder = TemporaryFolder()
    private val data = ByteArray(33000)
    private val hash = MessageDigest.getInstance("SHA-256").digest(data).joinToString("") { "%02x".format(it) }
    private val target get() = File(folder.root, "sample")
    private fun receive(size: Long = data.size.toLong(), checksum: String = hash,
                        active: () -> Boolean = { true }, progress: (Long) -> Unit = {}) =
        VerifiedPayload.receive(data.inputStream(), target, size, checksum, active, progress)

    @Test fun correctHashCommitsOnlyVerifiedBytes() {
        receive(checksum = hash.uppercase())
        assertArrayEquals(data, target.readBytes())
        assertEquals(1, folder.root.listFiles()!!.size)
    }

    @Test fun sizeMismatchNeverWritesPastLimitOrReplacesDestination() {
        target.writeText("previous")
        for (size in listOf(-1L, 32999L, 33001L)) {
            var last = 0L
            assertThrows(RuntimeException::class.java) { receive(size) { last = it } }
            assertTrue(last <= size.coerceAtLeast(0))
            assertEquals("previous", target.readText())
            assertEquals(1, folder.root.listFiles()!!.size)
        }
    }

    @Test fun malformedMissingOrChangedHashRejected() {
        for (checksum in listOf("", "z".repeat(64), "0".repeat(64))) {
            assertThrows(RuntimeException::class.java) { receive(checksum = checksum) }
        }
        assertEquals(0, folder.root.listFiles()!!.size)
    }

    @Test fun revokeAtLastChunkBlocksCommit() {
        var live = true
        assertThrows(IllegalStateException::class.java) {
            receive(active = { live }) { live = it < data.size }
        }
        assertEquals(0, folder.root.listFiles()!!.size)
    }
}
