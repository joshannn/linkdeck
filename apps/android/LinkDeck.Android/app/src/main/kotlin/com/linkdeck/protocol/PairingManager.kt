package com.linkdeck.protocol

import com.linkdeck.util.Logger
import kotlinx.coroutines.CoroutineDispatcher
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
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import java.io.File
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.nio.file.StandardCopyOption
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
    val enabledPlugins: Set<String> = emptySet(),
    val sendPlugins: Set<String> = enabledPlugins,
    val connectionPaused: Boolean = false
)

/**
 * Reactive state of the pairing flow.
 */
sealed class PairingState {
    object Idle : PairingState()
    // Each instance identifies exactly one prompt, even when a retry shows the same code.
    sealed class Request(val deviceId: String, val deviceName: String, val code: String) : PairingState()
    class IncomingRequest(id: String, name: String, code: String) : Request(id, name, code)
    class OutgoingRequest(id: String, name: String, code: String) : Request(id, name, code)
    data class Paired(val device: PairedDevice) : PairingState()
    data class Failed(val reason: String) : PairingState()
}

/**
 * Handles pairing negotiation, code computation from certificate fingerprints,
 * timeout management, and persistence of paired devices.
 */
class PairingManager(
    private val storageDir: File,
    private val scope: CoroutineScope,
    private val io: CoroutineDispatcher = Dispatchers.IO,
    private val now: () -> Long = { android.os.SystemClock.elapsedRealtime() }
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

    internal class OutgoingIntent(val expectedId: String?, val started: Long)

    private class Pending(
        val peer: PairingPeer,
        val request: PairingState.Request,
        val fingerprint: String,
        val started: Long,
        val plugins: Set<String>,
        val onPaired: () -> Unit,
        var sending: Boolean = false
    )

    private var outgoing: OutgoingIntent? = null
    private var pending: Pending? = null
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
                val records = json.parseToJsonElement(content).jsonArray
                _pairedDevices.value = records.map { record ->
                    val device = json.decodeFromJsonElement(PairedDevice.serializer(), record)
                    if ("sendPlugins" in record.jsonObject) device else {
                        val legacy = device.enabledPlugins.ifEmpty { FeatureAccess.legacyDefaults }
                        device.copy(enabledPlugins = legacy, sendPlugins = legacy)
                    }
                }
            } catch (e: Exception) {
                Logger.e("PairingManager", "Failed to load paired devices: ${e.message}", e)
                _pairedDevices.value = emptyList()
            }
        }
    }

    private fun saveDevices(devices: List<PairedDevice> = _pairedDevices.value): Boolean {
        val file = File(storageDir, DEVICES_FILE)
        val temp = File(storageDir, "$DEVICES_FILE.tmp")
        return try {
            temp.writeText(json.encodeToString(devices), StandardCharsets.UTF_8)
            Files.move(temp.toPath(), file.toPath(), StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING)
            true
        } catch (e: Exception) {
            Logger.e("PairingManager", "Failed to save paired devices", e)
            false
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

    // Hand the intent only to the reader created for the user's connect action.
    internal fun reserveOutgoing(expectedId: String?): OutgoingIntent? = synchronized(lock) {
        if (pending != null) return null
        OutgoingIntent(expectedId, now()).also { outgoing = it }
    }

    internal fun abandon(intent: OutgoingIntent?) = synchronized(lock) {
        if (outgoing === intent) outgoing = null
    }

    internal fun begin(
        peer: PairingPeer, localFingerprint: String, plugins: Set<String>,
        intent: OutgoingIntent? = null, onPaired: () -> Unit
    ): Boolean {
        val attempt = synchronized(lock) {
            if (intent != null) {
                if (outgoing !== intent) return false
                outgoing = null
                if (now() - intent.started >= Packet.PAIRING_TIMEOUT_MS ||
                    (intent.expectedId != null && intent.expectedId != peer.remoteDeviceId)) return false
            } else {
                outgoing?.let {
                    if (now() - it.started < Packet.PAIRING_TIMEOUT_MS) return false
                    outgoing = null
                }
            }
            val id = peer.remoteDeviceId?.takeIf { it.isNotBlank() } ?: return false
            val fp = peer.remoteFingerprint?.takeIf { it.isNotBlank() } ?: return false
            if (pending != null || !peer.availableForPairing || isDevicePaired(id)) return false
            val name = peer.remoteDeviceName ?: "PC"
            val code = computePairingCode(localFingerprint, fp)
            val request = if (intent != null) {
                PairingState.OutgoingRequest(id, name, code)
            } else {
                PairingState.IncomingRequest(id, name, code)
            }
            val current = Pending(peer, request, fp, intent?.started ?: now(), plugins, onPaired, sending = intent != null)
            pending = current
            _pairingState.value = request
            timeoutJob = scope.launch(io) {
                delay(Packet.PAIRING_TIMEOUT_MS - (now() - current.started))
                fail(current, "Pairing timed out")
            }
            current
        }
        if (intent == null) return true
        // Called on the socket reader. No response can be dispatched before this write returns.
        if (!peer.writePairing(Packet.pairRequest())) return fail(attempt, "Could not send pairing request")
        val ready = synchronized(lock) {
            attempt.sending = false
            pending === attempt && valid(attempt)
        }
        if (!ready) return fail(attempt, "Pairing expired or disconnected")
        return true
    }

    private fun valid(attempt: Pending): Boolean =
        attempt.peer.availableForPairing && attempt.peer.remoteDeviceId == attempt.request.deviceId &&
            attempt.peer.remoteFingerprint.equals(attempt.fingerprint, ignoreCase = true) &&
            now() - attempt.started < Packet.PAIRING_TIMEOUT_MS && !isDevicePaired(attempt.request.deviceId)

    internal fun remoteAccepted(peer: PairingPeer): Boolean {
        val attempt = synchronized(lock) {
            val current = pending ?: return false
            if (current.peer !== peer || current.request !is PairingState.OutgoingRequest || current.sending) return false
            current
        }
        return complete(attempt)
    }

    internal fun approve(request: PairingState.IncomingRequest): Boolean {
        val attempt = synchronized(lock) {
            val current = pending ?: return false
            if (current.request !== request || current.sending) return false
            current.sending = true
            current
        }
        if (!valid(attempt)) return fail(attempt, "Pairing expired or disconnected")
        if (!attempt.peer.writePairing(Packet.pairAccept())) return fail(attempt, "Could not send approval")
        return complete(attempt)
    }

    private fun complete(attempt: Pending): Boolean {
        synchronized(lock) {
            if (pending !== attempt) return false
            if (valid(attempt)) {
                val request = attempt.request
                val device = PairedDevice(request.deviceId, request.deviceName,
                    attempt.fingerprint.lowercase(), enabledPlugins = attempt.plugins)
                val devices = _pairedDevices.value + device
                if (saveDevices(devices)) {
                    _pairedDevices.value = devices
                    finish(PairingState.Paired(device))
                    attempt.onPaired()
                    return true
                }
            }
            finish(PairingState.Failed("Pairing expired, disconnected or could not be saved"))
        }
        attempt.peer.close("Pairing failed")
        return false
    }

    private fun finish(state: PairingState) {
        timeoutJob?.cancel()
        timeoutJob = null
        pending = null
        _pairingState.value = state
    }

    private fun fail(attempt: Pending, reason: String): Boolean {
        synchronized(lock) {
            if (pending !== attempt) return false
            finish(PairingState.Failed(reason))
        }
        attempt.peer.close(reason)
        return false
    }

    internal fun cancel(request: PairingState.Request) {
        val attempt = synchronized(lock) {
            val current = pending ?: return
            if (current.request !== request) return
            finish(PairingState.Idle)
            current
        }
        scope.launch(io) {
            attempt.peer.writePairing(Packet.pairReject())
            attempt.peer.close("Pairing cancelled")
        }
    }

    internal fun disconnected(peer: PairingPeer, reason: String = "Device disconnected") = synchronized(lock) {
        if (pending?.peer === peer) finish(PairingState.Failed(reason))
    }

    internal fun stopPairing() = synchronized(lock) {
        outgoing = null
        finish(PairingState.Idle)
    }

    fun dismissFailure(state: PairingState.Failed) = synchronized(lock) {
        if (_pairingState.value === state) _pairingState.value = PairingState.Idle
    }

    fun updateMacAddress(device: PairedDevice, mac: String): Boolean = synchronized(lock) {
        val stored = getPairedDevice(device.deviceId) ?: return false
        if (stored.certFingerprint != device.certFingerprint) return false
        val devices = _pairedDevices.value.map { if (it === stored) it.copy(macAddress = mac) else it }
        if (!saveDevices(devices)) return false
        _pairedDevices.value = devices
        true
    }

    internal fun setPaused(expected: PairedDevice, paused: Boolean): Boolean = synchronized(lock) {
        val stored = getPairedDevice(expected.deviceId) ?: return false
        if (stored.certFingerprint != expected.certFingerprint || stored.connectionPaused != expected.connectionPaused) return false
        val updated = _pairedDevices.value.map { if (it === stored) it.copy(connectionPaused = paused) else it }
        if (!saveDevices(updated)) return false
        _pairedDevices.value = updated
        true
    }

    fun unpairDevice(deviceId: String, expectedFingerprint: String? = null): Boolean = synchronized(lock) {
        val stored = getPairedDevice(deviceId) ?: return false
        if (expectedFingerprint != null && !stored.certFingerprint.equals(expectedFingerprint, true)) return false
        val devices = _pairedDevices.value.filterNot { it.deviceId == deviceId }
        if (!saveDevices(devices)) return false
        _pairedDevices.value = devices
        true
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

    fun revokeAll(expected: PairedDevice): Boolean = synchronized(lock) {
        val device = getPairedDevice(expected.deviceId) ?: return false
        if (device.certFingerprint != expected.certFingerprint) return false
        val revoked = device.copy(enabledPlugins = emptySet(), sendPlugins = emptySet())
        val devices = _pairedDevices.value.map { if (it === device) revoked else it }
        if (!saveDevices(devices)) return false
        _pairedDevices.value = devices
        true
    }

    fun setPluginEnabled(deviceId: String, pluginName: String, enabled: Boolean, sending: Boolean, expectedFingerprint: String? = null): Boolean =
        synchronized(lock) {
            val device = getPairedDevice(deviceId) ?: return false
            if (expectedFingerprint != null && device.certFingerprint != expectedFingerprint) return false
            if (pluginName !in FeatureAccess.legacyDefaults) return false
            val current = if (sending) device.sendPlugins else device.enabledPlugins
            val changed = if (enabled) current + pluginName else current - pluginName
            val updated = if (sending) device.copy(sendPlugins = changed) else device.copy(enabledPlugins = changed)
            val devices = _pairedDevices.value.map { if (it === device) updated else it }
            if (!saveDevices(devices)) return false
            _pairedDevices.value = devices
            true
        }

}

internal interface PairingPeer {
    val remoteDeviceId: String?
    val remoteDeviceName: String?
    val remoteFingerprint: String?
    val availableForPairing: Boolean
    fun writePairing(packet: Packet): Boolean
    fun close(reason: String? = null)
}
