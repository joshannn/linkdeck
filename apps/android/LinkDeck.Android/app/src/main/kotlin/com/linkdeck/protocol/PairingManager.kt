package com.linkdeck.protocol

import com.linkdeck.util.Logger
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.serialization.Serializable
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import java.io.File
import java.nio.charset.StandardCharsets
import java.security.MessageDigest

/**
 * Persisted information for a paired device.
 */
@Serializable
data class PairedDevice(
    val deviceId: String,
    val deviceName: String,
    val certFingerprint: String,
    val macAddress: String? = null,
    val lastSeen: Long = System.currentTimeMillis(),
    val enabledPlugins: Set<String> = emptySet()
)

/**
 * Reactive state of the pairing flow.
 */
sealed class PairingState {
    object Idle : PairingState()
    data class IncomingRequest(val deviceId: String, val deviceName: String, val code: String) : PairingState()
    data class OutgoingRequest(val deviceId: String, val deviceName: String, val code: String) : PairingState()
    data class Paired(val device: PairedDevice) : PairingState()
    data class Failed(val reason: String) : PairingState()
}

/**
 * Handles pairing negotiation, code computation from certificate fingerprints,
 * timeout management, and persistence of paired devices.
 */
class PairingManager(
    private val storageDir: File,
    private val scope: CoroutineScope
) {
    companion object {
        private const val DEVICES_FILE = "paired_devices.json"

        /**
         * Computes a 6-digit confirmation code deterministically from two certificate fingerprints.
         * Algorithm:
         * 1. Normalize fingerprints to lowercase
         * 2. Sort lexicographically and join with ":"
         * 3. Compute SHA-256 of the joined string
         * 4. Take first 6 hex characters, parse as integer, modulo 1,000,000
         * 5. Zero-pad to 6 digits
         */
        fun computePairingCode(fingerprintA: String, fingerprintB: String): String {
            val list = listOf(fingerprintA.lowercase().trim(), fingerprintB.lowercase().trim()).sorted()
            val joined = list.joinToString(":")
            val md = MessageDigest.getInstance("SHA-256")
            val hash = md.digest(joined.toByteArray(StandardCharsets.UTF_8))
            val hex = hash.take(3).joinToString("") { "%02x".format(it) } // 3 bytes = 6 hex chars
            val num = hex.toLong(16) % 1_000_000L
            return "%06d".format(num)
        }
    }

    private val json = Json {
        ignoreUnknownKeys = true
        encodeDefaults = true
        prettyPrint = true
    }

    private val _pairingState = MutableStateFlow<PairingState>(PairingState.Idle)
    val pairingState: StateFlow<PairingState> = _pairingState.asStateFlow()

    private val _pairedDevices = MutableStateFlow<List<PairedDevice>>(emptyList())
    val pairedDevices: StateFlow<List<PairedDevice>> = _pairedDevices.asStateFlow()

    private var timeoutJob: Job? = null
    private val lock = Any()

    init {
        loadDevices()
    }

    private fun loadDevices() {
        val file = File(storageDir, DEVICES_FILE)
        if (file.exists()) {
            try {
                val content = file.readText(StandardCharsets.UTF_8)
                var devices = json.decodeFromString<List<PairedDevice>>(content)
                val migrationMarker = File(storageDir, "screen_share_capability_v1")
                if (!migrationMarker.exists()) {
                    devices = devices.map { device ->
                        if (device.enabledPlugins.isEmpty() || "screen" in device.enabledPlugins) device
                        else device.copy(enabledPlugins = device.enabledPlugins + "screen")
                    }
                    _pairedDevices.value = devices
                    saveDevices()
                    migrationMarker.writeText("1", StandardCharsets.UTF_8)
                }
                _pairedDevices.value = devices
            } catch (e: Exception) {
                Logger.e("PairingManager", "Failed to load paired devices: ${e.message}", e)
                _pairedDevices.value = emptyList()
            }
        }
    }

    private fun saveDevices() {
        val file = File(storageDir, DEVICES_FILE)
        try {
            val content = json.encodeToString(_pairedDevices.value)
            file.writeText(content, StandardCharsets.UTF_8)
        } catch (e: Exception) {
            Logger.e("PairingManager", "Failed to save paired devices: ${e.message}", e)
        }
    }

    fun isDevicePaired(deviceId: String): Boolean {
        return _pairedDevices.value.any { it.deviceId == deviceId }
    }

    fun getPairedDevice(deviceId: String): PairedDevice? {
        return _pairedDevices.value.firstOrNull { it.deviceId == deviceId }
    }

    fun getDeviceByFingerprint(fingerprint: String): PairedDevice? {
        return _pairedDevices.value.firstOrNull {
            it.certFingerprint.equals(fingerprint, ignoreCase = true)
        }
    }

    fun startOutgoingPairing(deviceId: String, deviceName: String, localFp: String, remoteFp: String) {
        val code = computePairingCode(localFp, remoteFp)
        _pairingState.value = PairingState.OutgoingRequest(deviceId, deviceName, code)
        startTimeoutTimer("Pairing timed out after 60 seconds")
    }

    fun handleIncomingPairRequest(deviceId: String, deviceName: String, localFp: String, remoteFp: String) {
        val code = computePairingCode(localFp, remoteFp)
        _pairingState.value = PairingState.IncomingRequest(deviceId, deviceName, code)
        startTimeoutTimer("Pairing request timed out")
    }

    fun confirmPairing(
        deviceId: String,
        deviceName: String,
        remoteFingerprint: String,
        macAddress: String? = null,
        supportedPlugins: Set<String> = emptySet()
    ) {
        timeoutJob?.cancel()
        val newDevice = PairedDevice(
            deviceId = deviceId,
            deviceName = deviceName,
            certFingerprint = remoteFingerprint.lowercase().trim(),
            macAddress = macAddress,
            lastSeen = System.currentTimeMillis(),
            enabledPlugins = supportedPlugins
        )
        synchronized(lock) {
            val current = _pairedDevices.value.filter { it.deviceId != deviceId }
            _pairedDevices.value = current + newDevice
            saveDevices()
        }
        _pairingState.value = PairingState.Paired(newDevice)
        Logger.i("PairingManager", "Device paired successfully: $deviceName ($deviceId)")
    }

    fun rejectPairing(reason: String = "Pairing cancelled") {
        timeoutJob?.cancel()
        _pairingState.value = PairingState.Failed(reason)
    }

    fun unpairDevice(deviceId: String) {
        synchronized(lock) {
            _pairedDevices.value = _pairedDevices.value.filter { it.deviceId != deviceId }
            saveDevices()
        }
        Logger.i("PairingManager", "Unpaired device: $deviceId")
    }

    fun updateLastSeen(deviceId: String) {
        synchronized(lock) {
            _pairedDevices.value = _pairedDevices.value.map {
                if (it.deviceId == deviceId) it.copy(lastSeen = System.currentTimeMillis()) else it
            }
            saveDevices()
        }
    }

    fun renameDevice(deviceId: String, newName: String) {
        val trimmed = newName.trim()
        if (trimmed.isEmpty()) return
        synchronized(lock) {
            _pairedDevices.value = _pairedDevices.value.map {
                if (it.deviceId == deviceId) it.copy(deviceName = trimmed) else it
            }
            saveDevices()
        }
        Logger.i("PairingManager", "Renamed device $deviceId to $trimmed")
    }

    fun setPluginEnabled(deviceId: String, pluginName: String, enabled: Boolean, allPlugins: Set<String>) {
        synchronized(lock) {
            _pairedDevices.value = _pairedDevices.value.map { dev ->
                if (dev.deviceId == deviceId) {
                    val baseSet = if (dev.enabledPlugins.isEmpty()) allPlugins else dev.enabledPlugins
                    val updated = if (enabled) baseSet + pluginName else baseSet - pluginName
                    dev.copy(enabledPlugins = updated)
                } else dev
            }
            saveDevices()
        }
        Logger.i("PairingManager", "Plugin '$pluginName' set to $enabled for $deviceId")
    }

    fun isPluginEnabled(deviceId: String, pluginName: String): Boolean {
        val dev = getPairedDevice(deviceId) ?: return false
        return dev.enabledPlugins.isEmpty() || dev.enabledPlugins.contains(pluginName)
    }

    fun resetState() {
        timeoutJob?.cancel()
        _pairingState.value = PairingState.Idle
    }

    private fun startTimeoutTimer(reason: String) {
        timeoutJob?.cancel()
        timeoutJob = scope.launch(Dispatchers.IO) {
            delay(Packet.PAIRING_TIMEOUT_MS)
            if (_pairingState.value !is PairingState.Paired && _pairingState.value !is PairingState.Idle) {
                Logger.w("PairingManager", reason)
                _pairingState.value = PairingState.Failed(reason)
            }
        }
    }
}
