package com.linkdeck.protocol

import com.linkdeck.util.Logger
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.net.SocketException
import java.util.concurrent.ConcurrentLinkedQueue
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong
import javax.net.ssl.SSLSocket

/**
 * Lifecycle states of an active device connection.
 */
sealed class ConnectionState {
    object Connecting : ConnectionState()
    object Connected : ConnectionState()
    data class Paired(val deviceId: String, val deviceName: String) : ConnectionState()
    data class Disconnected(val reason: String? = null) : ConnectionState()
}

/**
 * Manages bidirectional communication over an active TLS TCP connection with a single device:
 * - Thread-safe send channel with background writer loop
 * - Buffered packet framing reader loop
 * - Rate limiting (max 60 packets/sec)
 * - Automatic 10s ping / 25s timeout heartbeat
 * - Clean teardown on errors or disconnect
 */
class DeviceConnection(
    val socket: SSLSocket,
    private val scope: CoroutineScope,
    val isIncoming: Boolean,
    identity: Packet,
    private val authorize: (DeviceConnection, String, Boolean) -> Boolean,
    private val onPacketReceived: (DeviceConnection, Packet) -> Unit,
    private val onDisconnected: (DeviceConnection, String?) -> Unit
) : PairingPeer {
    private val _state = MutableStateFlow<ConnectionState>(ConnectionState.Connected)
    val state: StateFlow<ConnectionState> = _state.asStateFlow()

    override var remoteDeviceId: String? = null
        private set
    override var remoteDeviceName: String? = null
        private set
    override var remoteFingerprint: String? = null
        private set

    internal var priority = ConnectionPriority(!isIncoming, identity.id, if (isIncoming) socket.port else socket.localPort)
        private set

    internal var supportsResume = false
        private set

    internal fun observeIdentity(packet: Packet) {
        supportsResume = packet.body["fileResume"]?.toString() == "1"
        if (isIncoming) priority = priority.copy(clientTime = packet.id)
    }

    internal val sessionToken = Any()
    internal val activity = SessionActivity()
    internal var capabilities: Set<String>? = null
        private set

    val roundTripTimeMs = AtomicLong(0L)

    private val sendChannel = Channel<Packet>(capacity = 128)
    private val isClosed = AtomicBoolean(false)

    private var readerJob: Job? = null
    private var writerJob: Job? = null
    private var heartbeatJob: Job? = null

    private val lastReceivedTime = AtomicLong(android.os.SystemClock.elapsedRealtime())
    val lastContactMs: Long get() = (android.os.SystemClock.elapsedRealtime() - lastReceivedTime.get()).coerceAtLeast(0)

    // Rate limiter: timestamps of packets received in current 1-second window
    private val rateWindow = ConcurrentLinkedQueue<Long>()

    private val framer: PacketFramer

    init {
        val inputStream = BufferedInputStream(socket.inputStream, 8192)
        val outputStream = BufferedOutputStream(socket.outputStream, 8192)
        framer = PacketFramer(inputStream, outputStream)

        // Extract remote certificate fingerprint
        val peerCert = TlsSocketFactory.getPeerCertificate(socket)
        if (peerCert != null) {
            remoteFingerprint = CertificateManager.getFingerprint(peerCert)
        }

        // Constructed on IO. Always flush identity before the reader can send a pair request.
        framer.writePacket(identity)
    }

    internal fun start() {
        if (isClosed.get()) return
        startReader()
        startWriter()
        startHeartbeat()
    }

    override val availableForPairing: Boolean
        get() = !isClosed.get() && state.value === ConnectionState.Connected

    // On IO only. PacketFramer serializes writes with the regular writer and flushes.
    override fun writePairing(packet: Packet): Boolean {
        if (!availableForPairing || packet.type !in setOf(PacketType.PAIR_REQUEST, PacketType.PAIR_ACCEPT, PacketType.PAIR_REJECT)) return false
        return try {
            framer.writePacket(packet)
            availableForPairing
        } catch (_: Exception) {
            false
        }
    }

    internal fun setIdentity(deviceId: String, deviceName: String, plugins: Set<String>?) {
        capabilities = plugins
        this.remoteDeviceId = deviceId
        this.remoteDeviceName = deviceName
    }

    internal fun setPaired(): Boolean {
        val id = remoteDeviceId ?: return false
        return !isClosed.get() && _state.compareAndSet(
            ConnectionState.Connected, ConnectionState.Paired(id, remoteDeviceName ?: "PC")
        )
    }

    /**
     * Enqueues a packet to be sent asynchronously over the TLS connection.
     * Non-blocking; returns true if enqueued, false if disconnected or queue full.
     */
    fun send(packet: Packet): Boolean {
        if (isClosed.get()) return false
        if (!canSend(packet.type)) {
            activity.record(packet.type, true, false)
            return false
        }
        val result = sendChannel.trySend(packet)
        return result.isSuccess
    }

    internal fun allows(type: String, sending: Boolean): Boolean =
        !isClosed.get() && state.value is ConnectionState.Paired && authorize(this, type, sending)

    private fun canSend(type: String) = FeatureAccess.transport(type) || allows(type, sending = true)

    private fun startReader() {
        readerJob = scope.launch(Dispatchers.IO) {
            try {
                while (isActive && !isClosed.get()) {
                    val packet = framer.readPacket() ?: break // EOF
                    lastReceivedTime.set(android.os.SystemClock.elapsedRealtime())

                    // Rate limiting check
                    if (isRateLimited()) {
                        Logger.w("DeviceConnection", "Dropping packet ${packet.type}: exceeded rate limit of ${Packet.MAX_PACKETS_PER_SECOND} pkts/sec")
                        continue
                    }

                    // Built-in handling for heartbeat packets
                    when (packet.type) {
                        PacketType.HEARTBEAT_PING -> {
                            val origTime = packet.body["timestamp"]?.toString()?.toLongOrNull() ?: System.currentTimeMillis()
                            send(Packet.pong(origTime))
                        }
                        PacketType.HEARTBEAT_PONG -> {
                            val pingTime = packet.body["timestamp"]?.toString()?.toLongOrNull()
                            if (pingTime != null) {
                                val rtt = System.currentTimeMillis() - pingTime
                                roundTripTimeMs.set(rtt)
                                Logger.d("DeviceConnection", "Heartbeat pong received from $remoteDeviceId, RTT: ${rtt}ms")
                            }
                        }
                        else -> {
                            onPacketReceived(this@DeviceConnection, packet)
                        }
                    }
                }
                closeInternal("Remote host closed connection")
            } catch (e: SocketException) {
                closeInternal("Socket closed: ${e.message}")
            } catch (e: Exception) {
                Logger.e("DeviceConnection", "Reader error: ${e.message}", e)
                closeInternal("Reader error: ${e.message}")
            }
        }
    }

    private fun startWriter() {
        writerJob = scope.launch(Dispatchers.IO) {
            try {
                for (packet in sendChannel) {
                    if (isClosed.get()) break
                    val allowed = canSend(packet.type)
                    if (allowed) framer.writePacket(packet)
                    activity.record(packet.type, true, allowed)
                }
            } catch (e: Exception) {
                closeInternal("Writer error: ${e.message}")
            }
        }
    }

    private fun startHeartbeat() {
        heartbeatJob = scope.launch(Dispatchers.IO) {
            while (isActive && !isClosed.get()) {
                delay(Packet.HEARTBEAT_INTERVAL_MS)
                if (isClosed.get()) break

                val now = System.currentTimeMillis()
                val elapsedSinceLast = lastContactMs

                if (elapsedSinceLast > Packet.HEARTBEAT_TIMEOUT_MS) {
                    Logger.w("DeviceConnection", "Heartbeat timeout (${elapsedSinceLast}ms > ${Packet.HEARTBEAT_TIMEOUT_MS}ms) for $remoteDeviceId")
                    closeInternal("Heartbeat timeout")
                    break
                }

                send(Packet.ping(now))
            }
        }
    }

    private fun isRateLimited(): Boolean {
        val now = System.currentTimeMillis()
        rateWindow.offer(now)
        val cutoff = now - 1000L
        while (true) {
            val head = rateWindow.peek() ?: break
            if (head < cutoff) {
                rateWindow.poll()
            } else {
                break
            }
        }
        return rateWindow.size > Packet.MAX_PACKETS_PER_SECOND
    }

    override fun close(reason: String?) {
        closeInternal(reason ?: "Explicit close requested")
    }

    private fun closeInternal(reason: String) {
        if (isClosed.compareAndSet(false, true)) {
            Logger.i("DeviceConnection", "Closing connection ($reason) with $remoteDeviceId")
            _state.value = ConnectionState.Disconnected(reason)

            activity.clear()
            sendChannel.close()
            heartbeatJob?.cancel()
            readerJob?.cancel()
            writerJob?.cancel()

            try {
                if (!socket.isClosed) {
                    socket.close()
                }
            } catch (ignored: Exception) {
            }

            onDisconnected(this, reason)
        }
    }
}
