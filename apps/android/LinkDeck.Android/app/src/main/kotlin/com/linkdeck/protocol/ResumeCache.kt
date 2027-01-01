package com.linkdeck.protocol

import java.io.*
import java.security.MessageDigest

/** Partial bytes stay private. No path or offset supplied by a remote peer is used as a filename. */
internal class ResumeCache(private val root: File, private val now: () -> Long = System::currentTimeMillis) {
    private val active = mutableSetOf<File>()
    private val discarded = mutableSetOf<File>()
    private val pattern = Regex("[0-9a-f]{64}-[0-9a-f]{64}\\.part")

    private fun key(vararg parts: String) = MessageDigest.getInstance("SHA-256")
        .digest(parts.joinToString("\u0000").encodeToByteArray()).joinToString("") { "%02x".format(it) }

    private fun files() = root.listFiles().orEmpty().filter { it.isFile && pattern.matches(it.name) }

    @Synchronized fun prune(trusted: Set<String>? = null) {
        val owners = trusted?.map { key(it) }?.toSet()
        for (file in files()) {
            if (owners != null && file.name.substringBefore('-') !in owners) {
                if (file in active) discarded.add(file) else file.delete()
            } else if (file !in active && now() - file.lastModified() !in 0 until TTL) file.delete()
        }
    }

    @Synchronized private fun reserve(id: String, pin: String, name: String, size: Long, checksum: String): File? {
        if (size !in 1..MAX_SIZE) return null
        require(id.isNotBlank() && pin.isNotBlank())
        if (!root.isDirectory && !root.mkdirs()) return null
        prune()
        val part = File(root, key(id) + "-" + key(pin.lowercase(), name, size.toString(), checksum.lowercase()) + ".part")
        check(part !in active) { "Already receiving this file" }
        val other = (files() + active).toSet() - part
        if (other.size >= 4) {
            val oldest = other.filterNot { it in active }.minByOrNull { it.lastModified() } ?: return null
            if (!oldest.delete()) return null
        }
        if (part.length() >= size) check(part.delete())
        active.add(part)
        return part
    }

    fun receive(input: InputStream, reply: OutputStream, destination: File, id: String, pin: String,
                name: String, size: Long, checksum: String, allowed: () -> Boolean,
                cancelled: () -> Boolean, progress: (Long) -> Unit) {
        VerifiedPayload.validate(size, checksum)
        check(allowed())
        val part = reserve(id, pin, name, size, checksum)
        var keep = false
        try {
            val offset = part?.length() ?: 0L
            DataOutputStream(reply).apply { writeLong(offset); flush() }
            if (part == null) {
                VerifiedPayload.receive(input, destination, size, checksum, allowed, progress)
                return
            }
            keep = true
            val buffer = ByteArray(32768)
            if (offset > 0) {
                val remote = ByteArray(32)
                DataInputStream(input).readFully(remote)
                val hash = MessageDigest.getInstance("SHA-256")
                part.inputStream().use { previous ->
                    while (true) {
                        check(allowed())
                        val n = previous.read(buffer)
                        if (n < 0) break
                        hash.update(buffer, 0, n)
                    }
                }
                if (!remote.contentEquals(hash.digest())) {
                    keep = false
                    error("Resume data changed. Send again to restart.")
                }
                progress(offset)
            }
            var total = offset
            FileOutputStream(part, true).use { output ->
                while (true) {
                    check(allowed())
                    val n = input.read(buffer)
                    if (n < 0) break
                    if (n > size - total) {
                        keep = false
                        error("Payload exceeds declared size")
                    }
                    check(allowed())
                    output.write(buffer, 0, n)
                    total += n
                    progress(total)
                }
            }
            check(total == size) { "Interrupted. Send the same file to resume." }
            keep = false
            part.inputStream().use { VerifiedPayload.receive(it, destination, size, checksum, allowed, {}) }
        } finally {
            if (part != null) synchronized(this) {
                active.remove(part)
                if (discarded.remove(part) || !keep || cancelled() || part.length() !in 1 until size) part.delete()
            }
        }
    }

    companion object {
        const val TTL = 86_400_000L
        const val MAX_SIZE = 512L * 1024 * 1024
    }
}
