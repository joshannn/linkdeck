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
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.net.InetAddress
import java.net.InetSocketAddress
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
    private var serverSocket: SSLServerSocket? = null
    private var serverJob: Job? = null

    private val connections = ConcurrentHashMap<String, DeviceConnection>()
    private val pendingConnections = ConcurrentHashMap<String, DeviceConnection>()
    private val pendingOutgoingPairHosts = ConcurrentHashMap.newKeySet<String>()
    private val connectingHosts = ConcurrentHashMap.newKeySet<String>()
    private val _activeConnections = MutableStateFlow<Map<String, DeviceConnection>>(emptyMap())
    val activeConnections: StateFlow<Map<String, DeviceConnection>> = _activeConnections.asStateFlow()

    // Reconnect state: deviceId -> current backoff delay in ms
    private val backoffDelays = ConcurrentHashMap<String, Long>()
    private val reconnectJobs = ConcurrentHashMap<String, Job>()

    // Last known address: deviceId -> host
    private val knownHosts = ConcurrentHashMap<String, String>()

    private val connectivityManager = context.getSystemService(Context.CONNECTIVITY_SERVICE) as? ConnectivityManager
    private var networkCallback: ConnectivityManager.NetworkCallback? = null

    fun start() {
        startServer()
        registerNetworkCallback()
        Logger.i("ConnectionManager", "Connection manager started")
    }

    fun stop() {
        unregisterNetworkCallback()
        stopServer()
        reconnectJobs.values.forEach { it.cancel() }
        reconnectJobs.clear()
        connections.values.forEach { it.close("Manager stopping") }
        connections.clear()
        pendingConnections.values.forEach { it.close("Manager stopping") }
        pendingConnections.clear()
        _activeConnections.value = emptyMap()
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
                var conn: DeviceConnection? = null
                conn = DeviceConnection(
                    socket = socket,
                    scope = scope,
                    isIncoming = true,
                    onPacketReceived = { connection, packet ->
                        handlePacket(connection, packet)
                    },
                    onDisconnected = { connection, reason ->
                        handleDisconnected(connection, reason)
                    }
                )

                // Send our identity packet immediately
                conn.send(
                    Packet.identity(
                        deviceId = localDeviceId,
                        deviceName = localDeviceName,
                        deviceType = "phone",
                        plugins = localPlugins
                    )
                )
            } catch (e: Exception) {
                Logger.e("ConnectionManager", "Error establishing incoming connection: ${e.message}", e)
                try {
                    socket.close()
                } catch (ignored: Exception) {
                }
            }
        }
    }

    /**
     * Connects to a remote device by host/port.
     */
    fun connectToDevice(host: String, port: Int = Packet.TCP_PORT, expectedFingerprint: String? = null) {
        if (!connectingHosts.add(host)) return

        scope.launch(Dispatchers.IO) {
            try {
                Logger.i("ConnectionManager", "Initiating outgoing TLS connection to $host:$port")
                val socket = tlsSocketFactory.createClientSocket(host, port, expectedFingerprint)

                var conn: DeviceConnection? = null
                conn = DeviceConnection(
                    socket = socket,
                    scope = scope,
                    isIncoming = false,
                    onPacketReceived = { connection, packet ->
                        handlePacket(connection, packet)
                    },
                    onDisconnected = { connection, reason ->
                        handleDisconnected(connection, reason)
                    }
                )

                // Send our identity packet immediately
                conn.send(
                    Packet.identity(
                        deviceId = localDeviceId,
                        deviceName = localDeviceName,
                        deviceType = "phone",
                        plugins = localPlugins
                    )
                )
            } catch (e: Exception) {
                Logger.w("ConnectionManager", "Failed to connect to $host:$port: ${e.message}")
            } finally {
                connectingHosts.remove(host)
            }
        }
    }

    /**
     * Connects to a remote device and initiates pairing once identity handshake completes.
     */
    fun initiatePairing(host: String, port: Int = Packet.TCP_PORT) {
        val existing = pendingConnections.values.firstOrNull {
            it.socket.inetAddress.hostAddress == host
        }
        if (existing != null) {
            val devId = existing.remoteDeviceId
            val devName = existing.remoteDeviceName ?: "PC"
            val remoteFp = existing.remoteFingerprint
            if (devId != null && remoteFp != null) {
                val localFp = CertificateManager.getFingerprint(tlsSocketFactory.localCertificate)
                existing.send(Packet.pairRequest())
                pairingManager.startOutgoingPairing(devId, devName, localFp, remoteFp)
                return
            }
        }
        pendingOutgoingPairHosts.add(host)
        connectToDevice(host, port, null)
    }

    fun acceptPairing(deviceId: String) {
        val conn = pendingConnections.remove(deviceId) ?: return
        val remoteFp = conn.remoteFingerprint ?: return
        val devName = conn.remoteDeviceName ?: "PC"
        pairingManager.confirmPairing(
            deviceId = deviceId,
            deviceName = devName,
            remoteFingerprint = remoteFp,
            supportedPlugins = localPlugins.toSet()
        )
        conn.send(Packet.pairAccept())
        conn.setPaired(deviceId, devName)
        connections[deviceId] = conn
        _activeConnections.value = connections.toMap()
        resetBackoff(deviceId)
    }

    fun rejectPairing(deviceId: String, reason: String = "user_rejected") {
        val conn = pendingConnections.remove(deviceId)
        conn?.send(Packet.pairReject(reason))
        conn?.close("Pairing rejected")
        pairingManager.rejectPairing(reason)
    }

    fun unpairDevice(deviceId: String) {
        connections.remove(deviceId)?.let { conn ->
            conn.send(Packet.pairUnpair())
            conn.close("Unpaired by user")
            _activeConnections.value = connections.toMap()
        }
        pendingConnections.remove(deviceId)?.close("Unpaired by user")
        resetBackoff(deviceId)
        pairingManager.unpairDevice(deviceId)
    }

    private fun handlePacket(connection: DeviceConnection, packet: Packet) {
        when (packet.type) {
            PacketType.IDENTITY -> {
                val remoteDevId = packet.body["deviceId"]?.toString()?.trim('"') ?: return
                val remoteDevName = packet.body["deviceName"]?.toString()?.trim('"') ?: "Unknown"
                val remoteFingerprint = connection.remoteFingerprint ?: return

                val remoteHost = connection.socket.inetAddress.hostAddress ?: ""
                knownHosts[remoteDevId] = remoteHost

                // Check if device is paired
                val pairedDevice = pairingManager.getPairedDevice(remoteDevId)
                if (pairedDevice != null) {
                    // Certificate Pinning Verification
                    if (!pairedDevice.certFingerprint.equals(remoteFingerprint, ignoreCase = true)) {
                        Logger.e("ConnectionManager", "Certificate mismatch for paired device $remoteDevId! Closing connection.")
                        connection.close("Certificate mismatch")
                        return
                    }

                    pendingConnections.remove(remoteDevId)
                    connection.setPaired(remoteDevId, remoteDevName)
                    connections[remoteDevId] = connection
                    _activeConnections.value = connections.toMap()
                    pairingManager.updateLastSeen(remoteDevId)
                    resetBackoff(remoteDevId)
                    Logger.i("ConnectionManager", "Connected and authenticated with paired device: $remoteDevName ($remoteDevId)")
                } else {
                    connection.setIdentity(remoteDevId, remoteDevName)
                    pendingConnections[remoteDevId] = connection
                    Logger.i("ConnectionManager", "Unpaired device connected: $remoteDevName ($remoteDevId). Awaiting pairing.")

                    if (pendingOutgoingPairHosts.remove(remoteHost)) {
                        val localFp = CertificateManager.getFingerprint(tlsSocketFactory.localCertificate)
                        connection.send(Packet.pairRequest())
                        pairingManager.startOutgoingPairing(remoteDevId, remoteDevName, localFp, remoteFingerprint)
                    }
                }
            }

            PacketType.PAIR_REQUEST -> {
                val remoteDevId = connection.remoteDeviceId
                    ?: packet.body["deviceId"]?.toString()?.trim('"')
                    ?: return
                val remoteDevName = connection.remoteDeviceName
                    ?: packet.body["deviceName"]?.toString()?.trim('"')
                    ?: "Unknown Device"
                val remoteFp = connection.remoteFingerprint ?: return
                connection.setIdentity(remoteDevId, remoteDevName)
                pendingConnections[remoteDevId] = connection
                val localFp = CertificateManager.getFingerprint(tlsSocketFactory.localCertificate)
                // Trigger incoming pairing dialog on phone
                pairingManager.handleIncomingPairRequest(remoteDevId, remoteDevName, localFp, remoteFp)
            }

            PacketType.PAIR_ACCEPT -> {
                val remoteDevId = connection.remoteDeviceId ?: return
                val remoteDevName = connection.remoteDeviceName ?: "PC"
                val remoteFp = connection.remoteFingerprint ?: return
                pendingConnections.remove(remoteDevId)
                pairingManager.confirmPairing(
                    deviceId = remoteDevId,
                    deviceName = remoteDevName,
                    remoteFingerprint = remoteFp,
                    supportedPlugins = localPlugins.toSet()
                )
                connection.setPaired(remoteDevId, remoteDevName)
                connections[remoteDevId] = connection
                _activeConnections.value = connections.toMap()
                resetBackoff(remoteDevId)
            }

            PacketType.PAIR_REJECT -> {
                val remoteDevId = connection.remoteDeviceId
                if (remoteDevId != null) pendingConnections.remove(remoteDevId)
                val reason = packet.body["reason"]?.toString()?.trim('"') ?: "Rejected"
                pairingManager.rejectPairing(reason)
                connection.close("Pairing rejected: $reason")
            }

            PacketType.PAIR_UNPAIR -> {
                val remoteDevId = connection.remoteDeviceId ?: return
                pendingConnections.remove(remoteDevId)
                pairingManager.unpairDevice(remoteDevId)
                connection.close("Unpaired by remote device")
            }

            else -> {
                // Enforce security: Reject packets from unpaired devices
                val devId = connection.remoteDeviceId
                if (devId == null || !pairingManager.isDevicePaired(devId)) {
                    Logger.w("ConnectionManager", "Rejecting packet ${packet.type} from unpaired device")
                    return
                }

                // Dispatch to application plugins
                onPacketReceived(connection, packet)
            }
        }
    }

    private fun handleDisconnected(connection: DeviceConnection, reason: String?) {
        val devId = connection.remoteDeviceId
        if (devId != null) {
            pendingConnections.remove(devId, connection)
            connections.remove(devId, connection)
            _activeConnections.value = connections.toMap()

            // If this was a paired device, schedule reconnect
            if (pairingManager.isDevicePaired(devId)) {
                scheduleReconnect(devId)
            }
        }
    }

    /**
     * Exponential backoff reconnect:
     * Delays: 1s -> 2s -> 4s -> 8s -> 16s -> 30s (cap)
     */
    fun getNextBackoffDelay(currentDelay: Long): Long {
        if (currentDelay <= 0) return Packet.RECONNECT_INITIAL_MS
        val next = (currentDelay * Packet.RECONNECT_MULTIPLIER).toLong()
        return next.coerceAtMost(Packet.RECONNECT_MAX_MS)
    }

    private fun scheduleReconnect(deviceId: String) {
        val currentDelay = backoffDelays[deviceId] ?: 0L
        val nextDelay = getNextBackoffDelay(currentDelay)
        backoffDelays[deviceId] = nextDelay

        reconnectJobs[deviceId]?.cancel()
        reconnectJobs[deviceId] = scope.launch(Dispatchers.IO) {
            Logger.d("ConnectionManager", "Scheduling reconnect to $deviceId in ${nextDelay}ms")
            delay(nextDelay)
            if (!isActive) return@launch

            val host = knownHosts[deviceId]
            val paired = pairingManager.getPairedDevice(deviceId)
            if (host != null && paired != null) {
                connectToDevice(host, Packet.TCP_PORT, paired.certFingerprint)
            }
        }
    }

    private fun resetBackoff(deviceId: String) {
        backoffDelays.remove(deviceId)
        reconnectJobs.remove(deviceId)?.cancel()
    }

    /**
     * Instantly triggers reconnect attempts for all paired disconnected devices
     * (used when Wi-Fi connects or screen turns on).
     */
    fun retryAllDisconnectedNow() {
        Logger.i("ConnectionManager", "Network change or wake event: triggering immediate reconnect for all paired devices")
        for (paired in pairingManager.pairedDevices.value) {
            if (!connections.containsKey(paired.deviceId)) {
                resetBackoff(paired.deviceId)
                val host = knownHosts[paired.deviceId]
                if (host != null) {
                    connectToDevice(host, Packet.TCP_PORT, paired.certFingerprint)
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
