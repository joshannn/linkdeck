package com.linkdeck.protocol

import android.content.Context
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.net.wifi.WifiManager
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
import kotlinx.serialization.Serializable
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.nio.charset.StandardCharsets
import java.util.concurrent.ConcurrentHashMap

/**
 * Information about a device discovered on the local network via mDNS or UDP broadcast.
 */
@Serializable
data class DiscoveredDevice(
    val deviceId: String,
    val deviceName: String,
    val deviceType: String,
    val host: String,
    val port: Int = Packet.TCP_PORT,
    val lastSeen: Long = System.currentTimeMillis()
)

/**
 * Discovers and advertises LinkDeck instances on the local Wi-Fi network:
 * 1. Primary: mDNS / DNS-SD (_linkdeck._tcp) via NsdManager
 * 2. Fallback: UDP broadcast on port 17160 every 5s
 * 3. Maintains reactive map of discovered devices with automatic staleness eviction
 */
class DiscoveryManager(
    private val context: Context,
    private val scope: CoroutineScope,
    private val localDeviceId: String,
    private val localDeviceName: String,
    private val localPlugins: List<String>
) {
    companion object {
        const val SERVICE_TYPE = "_linkdeck._tcp."
        const val UDP_BROADCAST_INTERVAL_MS = 5000L
        const val DEVICE_EXPIRATION_MS = 30000L
    }

    private val nsdManager = context.getSystemService(Context.NSD_SERVICE) as? NsdManager
    private val wifiManager = context.applicationContext.getSystemService(Context.WIFI_SERVICE) as? WifiManager
    private var multicastLock: WifiManager.MulticastLock? = null

    private val devicesMap = ConcurrentHashMap<String, DiscoveredDevice>()
    private val _discoveredDevices = MutableStateFlow<Map<String, DiscoveredDevice>>(emptyMap())
    val discoveredDevices: StateFlow<Map<String, DiscoveredDevice>> = _discoveredDevices.asStateFlow()

    private var registrationListener: NsdManager.RegistrationListener? = null
    private var discoveryListener: NsdManager.DiscoveryListener? = null

    private var udpSenderJob: Job? = null
    private var udpReceiverJob: Job? = null
    private var cleanupJob: Job? = null

    private var udpSocket: DatagramSocket? = null

    fun start() {
        acquireMulticastLock()
        registerMdnsService()
        discoverMdnsServices()
        startUdpBroadcast()
        startUdpReceiver()
        startCleanupLoop()
        Logger.i("DiscoveryManager", "Discovery service started")
    }

    fun stop() {
        stopUdpBroadcast()
        stopUdpReceiver()
        unregisterMdnsService()
        stopMdnsDiscovery()
        cleanupJob?.cancel()
        releaseMulticastLock()
        Logger.i("DiscoveryManager", "Discovery service stopped")
    }

    fun addManualDevice(host: String, port: Int = Packet.TCP_PORT) {
        val manualId = "manual-$host:$port"
        val dev = DiscoveredDevice(
            deviceId = manualId,
            deviceName = "Manual ($host)",
            deviceType = "desktop",
            host = host,
            port = port,
            lastSeen = System.currentTimeMillis()
        )
        devicesMap[manualId] = dev
        _discoveredDevices.value = devicesMap.toMap()
    }

    private fun acquireMulticastLock() {
        try {
            if (multicastLock == null) {
                multicastLock = wifiManager?.createMulticastLock("LinkDeckMulticastLock")?.apply {
                    setReferenceCounted(true)
                    acquire()
                }
            }
        } catch (e: Exception) {
            Logger.w("DiscoveryManager", "Failed to acquire multicast lock: ${e.message}")
        }
    }

    private fun releaseMulticastLock() {
        try {
            multicastLock?.let {
                if (it.isHeld) it.release()
            }
            multicastLock = null
        } catch (e: Exception) {
            Logger.w("DiscoveryManager", "Failed to release multicast lock: ${e.message}")
        }
    }

    private fun registerMdnsService() {
        if (nsdManager == null) return
        val serviceInfo = NsdServiceInfo().apply {
            serviceName = "LinkDeck-$localDeviceName-$localDeviceId"
            serviceType = SERVICE_TYPE
            port = Packet.TCP_PORT
            setAttribute("deviceId", localDeviceId)
            setAttribute("deviceName", localDeviceName)
            setAttribute("deviceType", "phone")
            setAttribute("protocolVersion", Packet.PROTOCOL_VERSION.toString())
        }

        registrationListener = object : NsdManager.RegistrationListener {
            override fun onServiceRegistered(serviceInfo: NsdServiceInfo) {
                Logger.i("DiscoveryManager", "mDNS service registered: ${serviceInfo.serviceName}")
            }

            override fun onRegistrationFailed(serviceInfo: NsdServiceInfo, errorCode: Int) {
                Logger.w("DiscoveryManager", "mDNS registration failed with code: $errorCode")
            }

            override fun onServiceUnregistered(serviceInfo: NsdServiceInfo) {
                Logger.d("DiscoveryManager", "mDNS service unregistered")
            }

            override fun onUnregistrationFailed(serviceInfo: NsdServiceInfo, errorCode: Int) {
                Logger.w("DiscoveryManager", "mDNS unregistration failed: $errorCode")
            }
        }

        try {
            nsdManager.registerService(serviceInfo, NsdManager.PROTOCOL_DNS_SD, registrationListener)
        } catch (e: Exception) {
            Logger.e("DiscoveryManager", "Error registering mDNS service: ${e.message}", e)
        }
    }

    private fun unregisterMdnsService() {
        registrationListener?.let { listener ->
            try {
                nsdManager?.unregisterService(listener)
            } catch (e: Exception) {
                Logger.w("DiscoveryManager", "Error unregistering mDNS: ${e.message}")
            }
            registrationListener = null
        }
    }

    private fun discoverMdnsServices() {
        if (nsdManager == null) return
        discoveryListener = object : NsdManager.DiscoveryListener {
            override fun onDiscoveryStarted(regType: String) {
                Logger.d("DiscoveryManager", "mDNS discovery started for $regType")
            }

            override fun onServiceFound(service: NsdServiceInfo) {
                if (service.serviceType == SERVICE_TYPE || service.serviceType.startsWith("_linkdeck")) {
                    resolveService(service)
                }
            }

            override fun onServiceLost(service: NsdServiceInfo) {
                Logger.d("DiscoveryManager", "mDNS service lost: ${service.serviceName}")
            }

            override fun onDiscoveryStopped(serviceType: String) {
                Logger.d("DiscoveryManager", "mDNS discovery stopped")
            }

            override fun onStartDiscoveryFailed(serviceType: String, errorCode: Int) {
                Logger.w("DiscoveryManager", "Failed to start mDNS discovery: $errorCode")
            }

            override fun onStopDiscoveryFailed(serviceType: String, errorCode: Int) {
                Logger.w("DiscoveryManager", "Failed to stop mDNS discovery: $errorCode")
            }
        }

        try {
            nsdManager.discoverServices(SERVICE_TYPE, NsdManager.PROTOCOL_DNS_SD, discoveryListener)
        } catch (e: Exception) {
            Logger.e("DiscoveryManager", "Error initiating mDNS discovery: ${e.message}", e)
        }
    }

    private fun resolveService(serviceInfo: NsdServiceInfo) {
        nsdManager?.resolveService(serviceInfo, object : NsdManager.ResolveListener {
            override fun onResolveFailed(serviceInfo: NsdServiceInfo, errorCode: Int) {
                Logger.w("DiscoveryManager", "Resolve failed for ${serviceInfo.serviceName}: $errorCode")
            }

            override fun onServiceResolved(resolved: NsdServiceInfo) {
                val host = resolved.host?.hostAddress ?: return
                val port = resolved.port
                val attributes = resolved.attributes

                val devId = attributes["deviceId"]?.let { String(it, StandardCharsets.UTF_8) }
                    ?: resolved.serviceName.substringAfterLast("-", resolved.serviceName)

                // Ignore own advertisement
                if (devId == localDeviceId) return

                val devName = attributes["deviceName"]?.let { String(it, StandardCharsets.UTF_8) } ?: resolved.serviceName
                val devType = attributes["deviceType"]?.let { String(it, StandardCharsets.UTF_8) } ?: "desktop"

                val discovered = DiscoveredDevice(
                    deviceId = devId,
                    deviceName = devName,
                    deviceType = devType,
                    host = host,
                    port = port,
                    lastSeen = System.currentTimeMillis()
                )
                devicesMap[devId] = discovered
                _discoveredDevices.value = devicesMap.toMap()
                Logger.d("DiscoveryManager", "mDNS device found: $devName ($host:$port)")
            }
        })
    }

    private fun stopMdnsDiscovery() {
        discoveryListener?.let { listener ->
            try {
                nsdManager?.stopServiceDiscovery(listener)
            } catch (e: Exception) {
                Logger.w("DiscoveryManager", "Error stopping mDNS discovery: ${e.message}")
            }
            discoveryListener = null
        }
    }

    private fun startUdpBroadcast() {
        udpSenderJob = scope.launch(Dispatchers.IO) {
            val identityPacket = Packet.identity(
                deviceId = localDeviceId,
                deviceName = localDeviceName,
                deviceType = "phone",
                plugins = localPlugins
            )
            val jsonPayload = (identityPacket.toJson() + "\n").toByteArray(StandardCharsets.UTF_8)

            while (isActive) {
                try {
                    val socket = DatagramSocket()
                    socket.broadcast = true
                    val packet = DatagramPacket(
                        jsonPayload,
                        jsonPayload.size,
                        InetAddress.getByName("255.255.255.255"),
                        Packet.UDP_PORT
                    )
                    socket.send(packet)
                    socket.close()
                } catch (e: Exception) {
                    Logger.d("DiscoveryManager", "UDP broadcast ping failed: ${e.message}")
                }
                delay(UDP_BROADCAST_INTERVAL_MS)
            }
        }
    }

    private fun stopUdpBroadcast() {
        udpSenderJob?.cancel()
    }

    private fun startUdpReceiver() {
        udpReceiverJob = scope.launch(Dispatchers.IO) {
            try {
                udpSocket = DatagramSocket(Packet.UDP_PORT).apply {
                    reuseAddress = true
                    broadcast = true
                }
                val buffer = ByteArray(2048)
                val packet = DatagramPacket(buffer, buffer.size)

                while (isActive) {
                    udpSocket?.receive(packet)
                    val senderIp = packet.address
                    if (!SubnetValidator.isLocalSubnet(senderIp, allowLoopback = true)) {
                        continue
                    }

                    val text = String(packet.data, packet.offset, packet.length, StandardCharsets.UTF_8).trim()
                    val parsed = Packet.fromJson(text)
                    if (parsed != null && parsed.type == PacketType.IDENTITY) {
                        val devId = parsed.body["deviceId"]?.toString()?.trim('"') ?: continue
                        if (devId == localDeviceId) continue

                        val devName = parsed.body["deviceName"]?.toString()?.trim('"') ?: "Unknown"
                        val devType = parsed.body["deviceType"]?.toString()?.trim('"') ?: "desktop"
                        val port = parsed.body["tcpPort"]?.toString()?.toIntOrNull() ?: Packet.TCP_PORT

                        val discovered = DiscoveredDevice(
                            deviceId = devId,
                            deviceName = devName,
                            deviceType = devType,
                            host = senderIp.hostAddress ?: "",
                            port = port,
                            lastSeen = System.currentTimeMillis()
                        )
                        devicesMap[devId] = discovered
                        _discoveredDevices.value = devicesMap.toMap()
                    }
                }
            } catch (e: Exception) {
                if (isActive) {
                    Logger.w("DiscoveryManager", "UDP receiver closed: ${e.message}")
                }
            } finally {
                udpSocket?.close()
                udpSocket = null
            }
        }
    }

    private fun stopUdpReceiver() {
        udpReceiverJob?.cancel()
        try {
            udpSocket?.close()
        } catch (ignored: Exception) {
        }
        udpSocket = null
    }

    private fun startCleanupLoop() {
        cleanupJob = scope.launch(Dispatchers.IO) {
            while (isActive) {
                delay(10000L)
                val now = System.currentTimeMillis()
                var changed = false
                val it = devicesMap.entries.iterator()
                while (it.hasNext()) {
                    val entry = it.next()
                    if (now - entry.value.lastSeen > DEVICE_EXPIRATION_MS) {
                        it.remove()
                        changed = true
                    }
                }
                if (changed) {
                    _discoveredDevices.value = devicesMap.toMap()
                }
            }
        }
    }
}
