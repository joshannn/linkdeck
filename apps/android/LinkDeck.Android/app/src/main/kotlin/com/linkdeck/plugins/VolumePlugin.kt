package com.linkdeck.plugins

import android.content.Context
import android.media.AudioManager
import com.linkdeck.protocol.ConnectionManager
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import com.linkdeck.util.Logger
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put

data class PcAppVolume(val name: String, val pid: Int, val level: Int, val muted: Boolean)
data class PcAudioOutput(val deviceId: String, val name: String, val isDefault: Boolean)

data class PcVolumeState(
    val masterLevel: Int = 50,
    val masterMuted: Boolean = false,
    val appSessions: List<PcAppVolume> = emptyList(),
    val outputDevices: List<PcAudioOutput> = emptyList(),
    val micMuted: Boolean = false
)

/**
 * Handles PC master and per-app audio mixer control, and synchronizes phone volume streams.
 */
class VolumePlugin(
    private val context: Context,
    private val connectionManager: ConnectionManager
) : Plugin {
    override val name: String = "volume"
    override val packetTypePrefix: String = "linkdeck.volume."

    private val audioManager = context.getSystemService(Context.AUDIO_SERVICE) as AudioManager

    private val _byPeer = MutableStateFlow<Map<DeviceConnection, PcVolumeState>>(emptyMap())
    val byPeer = _byPeer.asStateFlow()
    val connections get() = connectionManager.activeConnections

    override suspend fun initialize() {
        Logger.d("VolumePlugin", "Volume plugin initialized")
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        when (packet.type) {
            PacketType.VOLUME_STATE -> {
                parsePcVolumeState(connection, packet)
            }
            PacketType.VOLUME_REQUEST -> {
                sendPhoneVolumeState(connection)
            }
            PacketType.VOLUME_SET -> {
                handlePhoneVolumeSet(packet)
            }
        }
    }

    @Synchronized private fun parsePcVolumeState(connection: DeviceConnection, packet: Packet) {
        try {
            val id = connection.remoteDeviceId ?: return
            val peers = connectionManager.activeConnections.value
            if (peers[id] !== connection) return
            val previous = _byPeer.value[connection] ?: PcVolumeState()
            val body = packet.body

            var mLevel = previous.masterLevel
            var mMuted = previous.masterMuted
            if (body.containsKey("master")) {
                val master = body["master"]?.jsonObject
                mLevel = master?.get("level")?.jsonPrimitive?.intOrNull ?: mLevel
                mMuted = master?.get("muted")?.jsonPrimitive?.booleanOrNull ?: mMuted
            }

            val apps = mutableListOf<PcAppVolume>()
            body["apps"]?.jsonArray?.forEach { el ->
                if (el is JsonObject) {
                    val name = el["name"]?.jsonPrimitive?.content ?: "App"
                    val pid = el["pid"]?.jsonPrimitive?.intOrNull ?: 0
                    val level = el["level"]?.jsonPrimitive?.intOrNull ?: 0
                    val muted = el["muted"]?.jsonPrimitive?.booleanOrNull ?: false
                    apps.add(PcAppVolume(name, pid, level, muted))
                }
            }

            val outputs = mutableListOf<PcAudioOutput>()
            body["outputs"]?.jsonArray?.forEach { el ->
                if (el is JsonObject) {
                    val id = el["deviceId"]?.jsonPrimitive?.content
                        ?: el["id"]?.jsonPrimitive?.content
                        ?: ""
                    val name = el["name"]?.jsonPrimitive?.content ?: "Speaker"
                    val isDef = el["isDefault"]?.jsonPrimitive?.booleanOrNull ?: false
                    outputs.add(PcAudioOutput(id, name, isDef))
                }
            }

            val micMuted = body["micMuted"]?.jsonPrimitive?.booleanOrNull ?: false

            val updated = PcVolumeState(
                masterLevel = mLevel,
                masterMuted = mMuted,
                appSessions = apps,
                outputDevices = outputs,
                micMuted = micMuted
            )
            _byPeer.value = _byPeer.value.filterKeys { it in peers.values } + (connection to updated)
        } catch (e: Exception) {
            Logger.e("VolumePlugin", "Error parsing volume state: ${e.message}", e)
        }
    }

    private fun sendPhoneVolumeState(connection: DeviceConnection) {
        try {
            val maxMedia = audioManager.getStreamMaxVolume(AudioManager.STREAM_MUSIC).coerceAtLeast(1)
            val curMedia = audioManager.getStreamVolume(AudioManager.STREAM_MUSIC)
            val mediaPercent = (curMedia * 100) / maxMedia

            val maxRing = audioManager.getStreamMaxVolume(AudioManager.STREAM_RING).coerceAtLeast(1)
            val curRing = audioManager.getStreamVolume(AudioManager.STREAM_RING)
            val ringPercent = (curRing * 100) / maxRing

            val maxAlarm = audioManager.getStreamMaxVolume(AudioManager.STREAM_ALARM).coerceAtLeast(1)
            val curAlarm = audioManager.getStreamVolume(AudioManager.STREAM_ALARM)
            val alarmPercent = (curAlarm * 100) / maxAlarm

            val ringerMode = when (audioManager.ringerMode) {
                AudioManager.RINGER_MODE_SILENT -> "silent"
                AudioManager.RINGER_MODE_VIBRATE -> "vibrate"
                else -> "normal"
            }

            val body = buildJsonObject {
                put("streams", buildJsonObject {
                    put("media", mediaPercent)
                    put("ring", ringPercent)
                    put("alarm", alarmPercent)
                    put("ringerMode", ringerMode)
                })
            }

            connection.send(Packet(type = PacketType.VOLUME_STATE, body = body))
        } catch (e: Exception) {
            Logger.w("VolumePlugin", "Error sending phone volume state: ${e.message}")
        }
    }

    private fun handlePhoneVolumeSet(packet: Packet) {
        try {
            val body = packet.body
            val target = body["target"]?.jsonPrimitive?.content ?: ""
            val streamType = body["id"]?.jsonPrimitive?.content ?: "media"
            val levelPercent = body["level"]?.jsonPrimitive?.intOrNull ?: 50
            val ringerMode = body["ringerMode"]?.jsonPrimitive?.content

            if (ringerMode != null) {
                when (ringerMode) {
                    "silent" -> audioManager.ringerMode = AudioManager.RINGER_MODE_SILENT
                    "vibrate" -> audioManager.ringerMode = AudioManager.RINGER_MODE_VIBRATE
                    "normal" -> audioManager.ringerMode = AudioManager.RINGER_MODE_NORMAL
                }
            }

            if (target == "stream") {
                val stream = when (streamType) {
                    "ring" -> AudioManager.STREAM_RING
                    "alarm" -> AudioManager.STREAM_ALARM
                    else -> AudioManager.STREAM_MUSIC
                }
                val max = audioManager.getStreamMaxVolume(stream)
                val targetVol = (levelPercent * max) / 100
                audioManager.setStreamVolume(stream, targetVol, 0)
            }
        } catch (e: Exception) {
            Logger.w("VolumePlugin", "Error applying phone volume change: ${e.message}")
        }
    }

    // --- Outgoing Commands to PC ---

    fun setMasterVolume(deviceId: String, level: Int, muted: Boolean? = null) {
        val body = buildJsonObject {
            put("target", "master")
            put("level", level)
            if (muted != null) put("muted", muted)
        }
        connectionManager.send(deviceId, Packet(type = PacketType.VOLUME_SET, body = body))
    }

    fun setAppVolume(deviceId: String, pid: Int, level: Int, muted: Boolean? = null) {
        val body = buildJsonObject {
            put("target", "app")
            put("id", pid)
            put("level", level)
            if (muted != null) put("muted", muted)
        }
        connectionManager.send(deviceId, Packet(type = PacketType.VOLUME_SET, body = body))
    }

    fun requestPcVolumeState(deviceId: String) {
        connectionManager.send(deviceId, Packet(type = PacketType.VOLUME_REQUEST))
    }

    fun setOutputDevice(deviceId: String, outputId: String) {
        val body = buildJsonObject {
            put("target", "output")
            put("deviceId", outputId)
        }
        connectionManager.send(deviceId, Packet(type = PacketType.VOLUME_SET, body = body))
    }

    override suspend fun shutdown() {
        _byPeer.value = emptyMap()
    }
}
