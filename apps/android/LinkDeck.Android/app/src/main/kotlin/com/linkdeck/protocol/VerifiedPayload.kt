package com.linkdeck.protocol

import java.io.File
import java.io.InputStream
import java.io.OutputStream
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.security.MessageDigest

internal object VerifiedPayload {
    private val sha256 = Regex("[0-9a-fA-F]{64}")

    fun validate(size: Long, checksum: String) {
        require(size >= 0 && sha256.matches(checksum)) { "Invalid payload size or missing SHA-256" }
    }

    // The caller owns the streams. Never write even one byte past the declared length.
    fun copy(input: InputStream, output: OutputStream, size: Long, checksum: String,
             allowed: () -> Boolean, progress: (Long) -> Unit, skip: Long = 0) {
        validate(size, checksum)
        require(skip in 0..size) { "Resume offset exceeds file length" }
        val prefix = if (skip > 0) MessageDigest.getInstance("SHA-256") else null
        val hash = MessageDigest.getInstance("SHA-256")
        val buffer = ByteArray(32768)
        var total = 0L
        while (true) {
            check(allowed()) { "Transfer access ended" }
            val count = if (total < skip) input.read(buffer, 0, minOf(skip - total, buffer.size.toLong()).toInt())
                else input.read(buffer)
            if (count == -1) break
            check(count <= size - total) { "Payload exceeds declared size" }
            check(allowed()) { "Transfer access ended" }
            hash.update(buffer, 0, count)
            if (total < skip) {
                prefix!!.update(buffer, 0, count)
                if (total + count == skip) output.write(prefix.digest())
            } else output.write(buffer, 0, count)
            total += count
            progress(total)
        }
        check(total == size) { "Incomplete payload" }
        val actual = hash.digest().joinToString("") { "%02x".format(it) }
        check(actual.equals(checksum, ignoreCase = true)) { "Checksum verification failed" }
        check(allowed()) { "Transfer access ended" }
    }

    fun receive(input: InputStream, destination: File, size: Long, checksum: String,
                allowed: () -> Boolean, progress: (Long) -> Unit) {
        validate(size, checksum)
        require(destination.name !in setOf("", ".", ".."))
        val part = File.createTempFile("linkdeck-", ".part", destination.absoluteFile.parentFile)
        try {
            part.outputStream().use { copy(input, it, size, checksum, allowed, progress) }
            check(allowed()) { "Transfer access ended" }
            // Staging is app-private. Fail closed if the filesystem cannot commit atomically.
            Files.move(part.toPath(), destination.toPath(), StandardCopyOption.ATOMIC_MOVE)
        } finally {
            part.delete()
        }
    }
}
