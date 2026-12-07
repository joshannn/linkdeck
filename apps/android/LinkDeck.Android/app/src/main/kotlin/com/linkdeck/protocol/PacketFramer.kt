package com.linkdeck.protocol

import com.linkdeck.util.Logger
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.io.OutputStream
import java.nio.charset.StandardCharsets

/**
 * Handles framing of packets over a stream:
 * - Reads newline-delimited (\n) UTF-8 JSON lines up to [Packet.MAX_PACKET_SIZE]
 * - Formats outgoing packets with trailing newline and flushes
 * - Skips malformed or oversized lines without dropping the underlying connection
 */
class PacketFramer(
    private val inputStream: InputStream,
    private val outputStream: OutputStream
) {
    private val writeLock = Any()
    private val buffer = ByteArray(8192)
    private val currentLine = ByteArrayOutputStream(4096)

    /**
     * Reads the next complete packet from the input stream.
     * Blocks until a packet is available or returns null on end-of-stream.
     */
    fun readPacket(): Packet? {
        while (true) {
            val byteRead = inputStream.read()
            if (byteRead == -1) {
                // EOF
                return null
            }

            if (byteRead == '\n'.code) {
                val lineBytes = currentLine.toByteArray()
                currentLine.reset()

                if (lineBytes.isEmpty()) {
                    continue // Skip blank lines
                }

                if (lineBytes.size > Packet.MAX_PACKET_SIZE) {
                    Logger.w("PacketFramer", "Discarding oversized line of ${lineBytes.size} bytes (max ${Packet.MAX_PACKET_SIZE})")
                    continue
                }

                val lineString = String(lineBytes, StandardCharsets.UTF_8).trim()
                if (lineString.isEmpty()) continue

                val packet = Packet.fromJson(lineString)
                if (packet == null) {
                    Logger.w("PacketFramer", "Discarding malformed packet JSON: ${lineString.take(100)}...")
                    continue
                }
                return packet
            } else if (byteRead != '\r'.code) {
                if (currentLine.size() < Packet.MAX_PACKET_SIZE + 1024) {
                    currentLine.write(byteRead)
                }
            }
        }
    }

    /**
     * Serializes and sends a packet with a trailing newline character.
     * Thread-safe across multiple concurrent writers.
     */
    fun writePacket(packet: Packet) {
        val jsonString = packet.toJson()
        val bytes = (jsonString + "\n").toByteArray(StandardCharsets.UTF_8)
        synchronized(writeLock) {
            outputStream.write(bytes)
            outputStream.flush()
        }
    }
}
