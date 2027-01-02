package com.linkdeck.plugins

import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioTrack
import android.os.SystemClock
import java.io.DataInputStream
import java.util.UUID
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket

/** One pinned audio socket per mirror session. Only the receiver sends the ticket. */
internal class ScreenAudioChannel(private val listener: SSLServerSocket) {
    val ticket = UUID.randomUUID().toString().replace("-", "")
    val port = listener.localPort
    @Volatile private var socket: SSLSocket? = null
    @Volatile private var closed = false

    fun close() {
        closed = true
        runCatching { listener.close() }
        runCatching { socket?.close() }
    }

    private fun connect(active: () -> Boolean, connected: (SSLSocket) -> Unit) {
        listener.soTimeout = 15000
        (listener.accept() as SSLSocket).use { client ->
            socket = client
            listener.close()
            if (closed || !active()) return
            client.soTimeout = 10000
            client.tcpNoDelay = true
            client.startHandshake()
            if (!closed && active()) connected(client)
        }
    }

    fun send(projection: android.media.projection.MediaProjection, active: () -> Boolean, ready: () -> Unit) {
        connect(active) { client ->
            val proof = ByteArray(32)
            DataInputStream(client.inputStream).readFully(proof)
            require(proof.contentEquals(ticket.toByteArray(Charsets.US_ASCII)))
            if (!closed && active() && android.os.Build.VERSION.SDK_INT >= 29)
                PhonePlayback.stream(projection, client.outputStream, { !closed && active() }, ready)
        }
    }

    fun play(active: () -> Boolean, ready: () -> Unit) {
        connect(active) { client ->
            client.outputStream.write(ticket.toByteArray(Charsets.US_ASCII))
            client.outputStream.flush()
            val input = DataInputStream(client.inputStream)
            val rate = MirrorTiming.readRate(input)
            client.soTimeout = 0 // Loopback sends no packets while the desktop is silent.
            if (closed || !active()) return@connect
            val minimum = AudioTrack.getMinBufferSize(rate, AudioFormat.CHANNEL_OUT_STEREO, AudioFormat.ENCODING_PCM_16BIT)
            require(minimum > 0)
            val track = AudioTrack.Builder()
                .setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA)
                    .setContentType(AudioAttributes.CONTENT_TYPE_UNKNOWN).build())
                .setAudioFormat(AudioFormat.Builder().setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                    .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO).setSampleRate(rate).build())
                .setTransferMode(AudioTrack.MODE_STREAM)
                .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY)
                .setBufferSizeInBytes(maxOf(minimum, rate / 25 * 4))
                .build()
            try {
                track.play()
                ready()
                val timing = MirrorTiming()
                val bytes = ByteArray(38400)
                while (!closed && active()) {
                    val sent = input.readLong()
                    val size = MirrorTiming.blockSize(input.readInt())
                    input.readFully(bytes, 0, size)
                    if (closed || !active()) break
                    if (!timing.fresh(sent, SystemClock.elapsedRealtimeNanos() / 1000)) continue
                    var offset = 0
                    while (offset < size && !closed && active()) {
                        val written = track.write(bytes, offset, size - offset, AudioTrack.WRITE_BLOCKING)
                        check(written > 0)
                        offset += written
                    }
                }
            } finally {
                runCatching { track.pause(); track.flush() }
                track.release()
            }
        }
    }
}
