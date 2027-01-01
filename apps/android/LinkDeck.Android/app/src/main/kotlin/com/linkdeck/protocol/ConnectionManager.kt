package com.linkdeck.protocol

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import com.linkdeck.util.Logger
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.serialization.json.JsonPrimitive
import java.util.concurrent.ConcurrentHashMap
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket

/**
 * Manages the TCP server listener and active client connections to LinkDeck devices.
 * Implements exponential backoff reconnect, instant retry on network changes,
 * and routing of incoming packets.
 */
class ConnectionManager(
    private val context: Context,
    private val scope: CoroutineScope,
    private val tlsSocketFactory: TlsSocketFactory,
    val pairingManager: PairingManager,
    private val localDeviceId: String,
    private val localDeviceName: String,
    private val localPlugins: List<String>,
    private val onPacketReceived: (DeviceConnection, Packet) -> Unit
) {
    @Volatile internal var onForgotten: ((String, String) -> Unit)? = null

    private var serverSocket: SSLServerSocket? = null
    private var serverJob: Job? = null

    private val connections = ConcurrentHashMap<String, DeviceConnection>()
    private val pendingConnections = ConcurrentHashMap.newKeySet<DeviceConnection>()
    @Volatile private var stopped = false
    private val connectingHosts = ConcurrentHashMap.newKeySet<String>()
    private val _activeConnections = MutableStateFlow<Map<String, DeviceConnection>>(emptyMap())
    val activeConnections: StateFlow<Map<String, DeviceConnection>> = _activeConnections.asStateFlow()

    private val retries = PeerRetries(scope)
    fun retryPending(id: String) = retries.pending(id)

    // Last known address: deviceId -> host
    private val knownHosts = ConcurrentHashMap<String, String>()

    private val connectivityManager = context.getSystemService(Context.CONNECTIVITY_SERVICE) as? ConnectivityManager
    private var networkCallback: ConnectivityManager.NetworkCallback? = null

    fun start() {
        stopped = false
        startServer()
        registerNetworkCallback()
        Logger.i("ConnectionManager", "Connection manager started")
    }

    fun stop() {
        stopped = true
        pairingManager.stopPairing()
        unregisterNetworkCallback()
        stopServer()
        retries.stop()
        connections.values.forEach { it.close("Manager stopping") }
        connections.clear()
        pendingConnections.forEach { it.close("Manager stopping") }
        pendingConnections.clear()
        publishConnections()
        Logger.i("ConnectionManager", "Connection manager stopped")
    }

    private fun startServer() {
        serverJob = scope.launch(Dispatchers.IO) {
            try {
                // Accept any valid TLS peer handshake on incoming port; pairing/pinning is enforced post-handshake
                serverSocket = tlsSocketFactory.createServerSocket(Packet.TCP_PORT)
                Logger.i("ConnectionManager", "TLS TCP server listening on port ${Packet.TCP_PORT}")

                while (isActive) {
                    val clientSocket = serverSocket?.accept() as? SSLSocket ?: break

                    // Validate source IP is within local subnet
                    val remoteAddr = clientSocket.inetAddress
                    if (!SubnetValidator.isLocalSubnet(remoteAddr, allowLoopback = true)) {
                        Logger.w("ConnectionManager", "Rejecting connection from non-local IP: $remoteAddr")
                        try {
                            clientSocket.close()
                        } catch (ignored: Exception) {
                        }
                        continue
                    }

                    handleIncomingSocket(clientSocket)
                }
            } catch (e: Exception) {
                if (isActive) {
                    Logger.e("ConnectionManager", "Server socket error: ${e.message}", e)
                }
            }
        }
    }

    private fun stopServer() {
        serverJob?.cancel()
        try {
            serverSocket?.close()
        } catch (ignored: Exception) {
        }
        serverSocket = null
    }

    private fun handleIncomingSocket(socket: SSLSocket) {
        scope.launch(Dispatchers.IO) {
            try {
                openConnection(socket, incoming = true)
            } catch (e: Exception) {
                Logger.e("ConnectionManager", "Error establishing incoming connection: ${e.message}", e)
                try {
                    socket.close()
                } catch (ignored: Exception) {
                }
            }
        }
    }

    private fun openConnection(
        socket: SSLSocket, incoming: Boolean, intent: PairingManager.OutgoingIntent? = null
    ): DeviceConnection {
        val conn = DeviceConnection(
            socket = socket, scope = scope, isIncoming = incoming,
            authorize = { peer, type, sending -> FeatureAccess.allows(owner(peer), type, sending) },
            identity = Packet.identity(localDeviceId, localDeviceName, plugins = localPlugins),
            onPacketReceived = { peer, packet -> handlePacket(peer, packet, intent) },
            onDisconnected = { peer, _ ->
                pairingManager.abandon(intent)
                handleDisconnected(peer)
            }
        )
        pendingConnections.add(conn)
        if (stopped) conn.close("Manager stopping") else conn.start()
        return conn
    }

    fun connectToDevice(host: String, port: Int = Packet.TCP_PORT, expectedFingerprint: String? = null) {
        if (expectedFingerprint != null && pairingManager.getDeviceByFingerprint(expectedFingerprint)?.connectionPaused != false) return
        connect(host, port, expectedFingerprint, null)
    }

    fun initiatePairing(host: String, port: Int = Packet.TCP_PORT, expectedId: String? = null) {
        if (stopped) return
        val intent = pairingManager.reserveOutgoing(expectedId) ?: return
        connect(host, port, null, intent)
    }

    private fun connect(host: String, port: Int, fingerprint: String?, intent: PairingManager.OutgoingIntent?): Job? {
        // Explicit pairing always owns a fresh socket. A discovery or reconnect socket
        // on the same host must never inherit that intent.
        if (stopped || (intent == null && !connectingHosts.add(host))) return null
        return scope.launch(Dispatchers.IO) {
            try {
                val socket = tlsSocketFactory.createClientSocket(host, port, fingerprint)
                try {
                    val peer = openConnection(socket, incoming = false, intent = intent)
                    if (fingerprint != null) {
                        // Keep the dial reserved through authentication, not just the TLS handshake.
                        val ready = withTimeoutOrNull(10_000) {
                            peer.state.first { it !is ConnectionState.Connected }
                        }
                        if (ready == null && peer.state.value is ConnectionState.Connected)
                            peer.close("Identity timeout")
                    }
                } catch (e: Exception) {
                    socket.close()
                    throw e
                }
            } catch (e: Exception) {
                pairingManager.abandon(intent)
                Logger.w("ConnectionManager", "Failed to connect to $host:$port: ${e.message}")
            } finally {
                if (intent == null) connectingHosts.remove(host)
            }
        }
    }

    fun acceptPairing(request: PairingState.IncomingRequest) {
        scope.launch(Dispatchers.IO) { pairingManager.approve(request) }
    }

    fun rejectPairing(request: PairingState.Request) {
        pairingManager.cancel(request)
    }

    fun pauseDevice(device: PairedDevice): Boolean {
        if (!pairingManager.setPaused(device, true)) return false
        resetBackoff(device.deviceId)
        connections[device.deviceId]?.close("Disconnected locally")
        return true
    }

    fun reconnectDevice(device: PairedDevice, discovered: DiscoveredDevice?): Boolean {
        val current = pairingManager.getPairedDevice(device.deviceId) ?: return false
        if (current.certFingerprint != device.certFingerprint || current.connectionPaused != device.connectionPaused) return false
        if (current.connectionPaused && !pairingManager.setPaused(current, false)) return false
        resetBackoff(device.deviceId)
        val nearby = discovered?.takeIf { it.deviceId == device.deviceId }
        val host = nearby?.host ?: knownHosts[device.deviceId]
        if (host != null) {
            connectToDevice(host, nearby?.port ?: Packet.TCP_PORT, current.certFingerprint)
            scheduleReconnect(device.deviceId)
        }
        return true
    }

    fun unpairDevice(device: PairedDevice): Boolean {
        val deviceId = device.deviceId
        if (!pairingManager.unpairDevice(deviceId, device.certFingerprint)) return false
        onForgotten?.invoke(deviceId, device.certFingerprint)
        knownHosts.remove(deviceId)
        connections.remove(deviceId)?.let { conn ->
            conn.send(Packet.pairUnpair())
            conn.close("Unpaired by user")
            publishConnections()
        }
        pendingConnections.filter { it.remoteDeviceId == deviceId }.forEach { it.close("Unpaired by user") }
        resetBackoff(deviceId)
        return true
    }

    // Serialize snapshot construction with publication. A slow old callback cannot
    // overwrite the latest view after a second peer connects or disconnects.
    @Synchronized private fun publishConnections() {
        _activeConnections.value = if (stopped) emptyMap() else connections.toMap()
    }

    private fun owner(connection: DeviceConnection): PairedDevice? {
        if (stopped || connection.state.value !is ConnectionState.Paired) return null
        val id = connection.remoteDeviceId ?: return null
        val device = pairingManager.getPairedDevice(id)
        return device?.takeIf { FeatureAccess.owns(connection, connections[id], it, connection.remoteFingerprint) }
    }

    private fun activate(connection: DeviceConnection) {
        val id = connection.remoteDeviceId ?: return
        if (stopped || !pendingConnections.remove(connection) || !connection.setPaired()) return
        var previous: DeviceConnection? = null
        val winner = connections.compute(id) { _, existing ->
            if (connection.state.value !is ConnectionState.Paired || stopped) existing
            else if (existing != null && owner(existing) != null && !connection.priority.winsOver(existing.priority)) {
                existing
            } else {
                previous = existing
                connection
            }
        }
        if (winner !== connection) {
            connection.close("Redundant paired connection")
            return
        }
        if (owner(connection) == null) {
            connection.close("Pairing changed or paused")
            previous?.close("Pairing changed or paused")
            return
        }
        connection.socket.inetAddress?.hostAddress?.let { knownHosts[id] = it }
        resetBackoff(id)
        publishConnections()
        previous?.close("Replaced by authenticated connection")
        // A disconnect may have raced registration while this socket was still pending.
        if (connection.state.value is ConnectionState.Disconnected) {
            handleDisconnected(connection)
            scheduleReconnect(id)
        }
    }

    private fun beginPairing(connection: DeviceConnection, intent: PairingManager.OutgoingIntent?) {
        if (connection !in pendingConnections || stopped) return
        val localFp = CertificateManager.getFingerprint(tlsSocketFactory.localCertificate)
        val started = pairingManager.begin(connection, localFp, localPlugins.toSet(), intent) {
            activate(connection)
        }
        if (!started && intent != null) connection.close("Pairing request unavailable")
    }

    private fun handlePacket(
        connection: DeviceConnection, packet: Packet, intent: PairingManager.OutgoingIntent?
    ) {
        if (stopped) return
        when (packet.type) {
            PacketType.IDENTITY -> {
                if (connection.remoteDeviceId != null || !connection.availableForPairing) {
                    connection.close("Repeated identity")
                    return
                }
                val id = (packet.body["deviceId"] as? JsonPrimitive)?.takeIf { it.isString }?.content
                val fp = connection.remoteFingerprint
                if (id.isNullOrBlank() || !id.matches(Regex("[a-zA-Z0-9._-]{1,128}")) || fp.isNullOrBlank()) {
                    connection.close("Invalid identity")
                    return
                }
                val name = (packet.body["deviceName"] as? JsonPrimitive)?.content?.ifBlank { "PC" } ?: "PC"
                val paired = pairingManager.getPairedDevice(id)
                if (paired != null && !paired.certFingerprint.equals(fp, ignoreCase = true)) {
                    connection.close("Certificate mismatch")
                    return
                }
                if (paired?.connectionPaused == true) {
                    connection.close("Connection paused")
                    return
                }
                connection.observeIdentity(packet)
                connection.setIdentity(id, name, SessionActivity.capabilities(packet.body["plugins"]))
                if (paired != null) {
                    pairingManager.abandon(intent)
                    activate(connection)
                    pairingManager.updateLastSeen(id)
                } else if (intent != null) {
                    beginPairing(connection, intent)
                }
            }

            PacketType.PAIR_REQUEST -> {
                if (connection.remoteDeviceId != null && intent == null) beginPairing(connection, null)
            }

            PacketType.PAIR_ACCEPT -> pairingManager.remoteAccepted(connection)

            PacketType.PAIR_REJECT -> {
                if (connection in pendingConnections) {
                    pairingManager.disconnected(connection, "Pairing rejected")
                    connection.close("Pairing rejected")
                }
            }

            else -> {
                if (packet.type == PacketType.PAIR_UNPAIR) {
                    val device = owner(connection) ?: return
                    if (!connections.remove(device.deviceId, connection)) return
                    publishConnections()
                    if (pairingManager.unpairDevice(device.deviceId, device.certFingerprint))
                        onForgotten?.invoke(device.deviceId, device.certFingerprint)
                    connection.close("Unpaired by remote device")
                } else if (owner(connection) != null) {
                    val allowed = connection.allows(packet.type, sending = false)
                    connection.activity.record(packet.type, false, allowed)
                    if (allowed) onPacketReceived(connection, packet)
                }
            }
        }
    }

    private fun handleDisconnected(connection: DeviceConnection) {
        pendingConnections.remove(connection)
        pairingManager.disconnected(connection)
        val id = connection.remoteDeviceId ?: return
        if (!connections.remove(id, connection)) return
        publishConnections()
        if (!stopped && pairingManager.getPairedDevice(id)?.connectionPaused == false) scheduleReconnect(id)
    }

    private fun scheduleReconnect(id: String) {
        val pin = pairingManager.getPairedDevice(id)?.certFingerprint ?: return
        retries.schedule(id, eligible = {
            val paired = pairingManager.getPairedDevice(id)
            !stopped && !connections.containsKey(id) && knownHosts.containsKey(id) &&
                paired != null && !paired.connectionPaused && paired.certFingerprint == pin
        }) {
            val job = knownHosts[id]?.let { connect(it, Packet.TCP_PORT, pin, null) }
            job?.join()
        }
    }

    private fun resetBackoff(deviceId: String) = retries.reset(deviceId)

    /**
     * Instantly triggers reconnect attempts for all paired disconnected devices
     * (used when Wi-Fi connects or screen turns on).
     */
    fun retryAllDisconnectedNow() {
        Logger.i("ConnectionManager", "Network change or wake event: triggering immediate reconnect for all paired devices")
        for (paired in pairingManager.pairedDevices.value) {
            if (!paired.connectionPaused && !connections.containsKey(paired.deviceId)) {
                resetBackoff(paired.deviceId)
                val host = knownHosts[paired.deviceId]
                if (host != null) {
                    connectToDevice(host, Packet.TCP_PORT, paired.certFingerprint)
                    scheduleReconnect(paired.deviceId)
                }
            }
        }
    }

    fun send(deviceId: String, packet: Packet): Boolean {
        val conn = connections[deviceId] ?: return false
        return conn.send(packet)
    }

    fun broadcast(packet: Packet) {
        connections.values.forEach { it.send(packet) }
    }

    private fun registerNetworkCallback() {
        if (connectivityManager == null) return
        val request = NetworkRequest.Builder()
            .addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
            .build()

        networkCallback = object : ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: Network) {
                Logger.i("ConnectionManager", "Wi-Fi / Network available. Triggering reconnect.")
                retryAllDisconnectedNow()
            }

            override fun onLost(network: Network) {
                Logger.w("ConnectionManager", "Network connection lost")
            }
        }

        try {
            connectivityManager.registerNetworkCallback(request, networkCallback!!)
        } catch (e: Exception) {
            Logger.w("ConnectionManager", "Failed to register network callback: ${e.message}")
        }
    }

    private fun unregisterNetworkCallback() {
        networkCallback?.let {
            try {
                connectivityManager?.unregisterNetworkCallback(it)
            } catch (ignored: Exception) {
            }
            networkCallback = null
        }
    }
}
