package com.linkdeck.plugins

import java.io.InputStream
import java.nio.ByteBuffer

/** Clipboard images are explicit PNG payloads. Never read arbitrary clipboard URIs. */
internal object ClipboardImage {
    const val MAX_BYTES = 1024 * 1024
    private val png = byteArrayOf(-119, 80, 78, 71, 13, 10, 26, 10)

    fun read(input: InputStream): ByteArray {
        val bytes = ByteArray(MAX_BYTES + 1)
        var count = 0
        while (count < bytes.size) {
            val read = input.read(bytes, count, bytes.size - count)
            if (read <= 0) break
            count += read
        }
        require(count in 33..MAX_BYTES && bytes.copyOfRange(0, 8).contentEquals(png))
        val header = ByteBuffer.wrap(bytes)
        require(header.getInt(8) == 13 && header.getInt(12) == 0x49484452)
        require(header.getInt(16) in 1..4096 && header.getInt(20) in 1..4096)
        return bytes.copyOf(count)
    }
}
