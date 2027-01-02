package com.linkdeck.plugins

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import com.linkdeck.protocol.ConnectionManager
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.FileTransferManager
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import com.linkdeck.util.Logger
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.doubleOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.longOrNull
import kotlinx.serialization.json.put
import java.io.File

data class PcPlayer(
    val id: String,
    val name: String,
    val isActive: Boolean,
    val title: String = "",
    val artist: String = "",
    val album: String = "",
    val positionMs: Long = 0L,
    val durationMs: Long = 0L,
    val isPlaying: Boolean = false,
    val albumArtAvailable: Boolean = false
)

data class PcMediaState(
    val title: String = "",
    val artist: String = "",
    val album: String = "",
    val appName: String = "",
    val positionMs: Long = 0L,
    val durationMs: Long = 0L,
    val isPlaying: Boolean = false,
    val shuffle: Boolean? = null,
    val repeat: String? = null,
    val playbackSpeed: Double = 1.0,
    val players: List<PcPlayer> = emptyList(),
    val activePlayerId: String = "",
    val albumArtAvailable: Boolean = false,
    val albumArtBitmap: Bitmap? = null
)

/**
 * Handles PC media playback control, album art reception over TLS,
 * and reporting active phone media to PC.
 */
class MediaPlugin(
    private val context: Context,
    private val scope: CoroutineScope,
    private val connectionManager: ConnectionManager,
    private val fileTransferManager: FileTransferManager
) : Plugin {
    override val name: String = "media"
    override val packetTypePrefix: String = "linkdeck.media."

    private val _sessions = MutableStateFlow<Map<DeviceConnection, PcMediaState>>(emptyMap())
    val sessions = _sessions.asStateFlow()

    @Synchronized private fun publish(peer: DeviceConnection, state: PcMediaState) {
        val active = connectionManager.activeConnections.value.values
        if (peer !in active) return
        _sessions.value = _sessions.value.filterKeys { it in active } + (peer to state)
    }

    override suspend fun initialize() {
        Logger.d("MediaPlugin", "Media plugin initialized")
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        when (packet.type) {
            PacketType.MEDIA_STATE -> {
                parsePcMediaState(connection, packet)
            }
            PacketType.MEDIA_ALBUMART -> {
                receiveAlbumArt(connection, packet)
            }
            PacketType.MEDIA_COMMAND -> {
                handleIncomingMediaCommandFromPc(packet)
            }
            PacketType.MEDIA_REQUEST -> {
                com.linkdeck.service.LinkDeckNotificationListenerService.instance?.publishCurrentMediaState()
            }
        }
    }

    private fun handleIncomingMediaCommandFromPc(packet: Packet) {
        val action = packet.body["action"]?.jsonPrimitive?.content ?: return
        val value = packet.body["value"]?.jsonPrimitive?.longOrNull
        com.linkdeck.service.LinkDeckNotificationListenerService.instance?.executePhoneMediaCommand(action, value)
    }

    @Synchronized private fun parsePcMediaState(connection: DeviceConnection, packet: Packet) {
        try {
            val body = packet.body
            val title = body["title"]?.jsonPrimitive?.content ?: ""
            val artist = body["artist"]?.jsonPrimitive?.content ?: ""
            val album = body["album"]?.jsonPrimitive?.content ?: ""
            val app = body["app"]?.jsonPrimitive?.content ?: ""
            val position = body["position"]?.jsonPrimitive?.longOrNull ?: 0L
            val duration = body["duration"]?.jsonPrimitive?.longOrNull ?: 0L
            val playing = body["playing"]?.jsonPrimitive?.booleanOrNull ?: false
            val shuffle = body["shuffle"]?.jsonPrimitive?.booleanOrNull
            val repeat = body["repeat"]?.jsonPrimitive?.content
            val speed = body["speed"]?.jsonPrimitive?.doubleOrNull ?: 1.0
            val activePlayer = body["activePlayer"]?.jsonPrimitive?.content ?: ""
            val artAvailable = body["albumArtAvailable"]?.jsonPrimitive?.booleanOrNull ?: false

            val playersList = mutableListOf<PcPlayer>()
            body["players"]?.jsonArray?.forEach { el ->
                if (el is JsonObject) {
                    val id = el["id"]?.jsonPrimitive?.content ?: ""
                    val pName = el["name"]?.jsonPrimitive?.content ?: id
                    val active = el["isActive"]?.jsonPrimitive?.booleanOrNull ?: false
                    val playerTitle = el["title"]?.jsonPrimitive?.content ?: ""
                    val playerArtist = el["artist"]?.jsonPrimitive?.content ?: ""
                    val playerAlbum = el["album"]?.jsonPrimitive?.content ?: ""
                    val playerPosition = el["position"]?.jsonPrimitive?.longOrNull ?: 0L
                    val playerDuration = el["duration"]?.jsonPrimitive?.longOrNull ?: 0L
                    val playerPlaying = el["playing"]?.jsonPrimitive?.booleanOrNull ?: false
                    val playerHasArt = el["albumArtAvailable"]?.jsonPrimitive?.booleanOrNull ?: false
                    playersList.add(
                        PcPlayer(
                            id = id,
                            name = pName,
                            isActive = active,
                            title = playerTitle,
                            artist = playerArtist,
                            album = playerAlbum,
                            positionMs = playerPosition,
                            durationMs = playerDuration,
                            isPlaying = playerPlaying,
                            albumArtAvailable = playerHasArt
                        )
                    )
                }
            }

            val previous = _sessions.value[connection]
            val currentArt = previous?.takeIf {
                artAvailable && title == it.title && artist == it.artist && activePlayer == it.activePlayerId
            }?.albumArtBitmap

            publish(connection, PcMediaState(
                title = title,
                artist = artist,
                album = album,
                appName = app,
                positionMs = position,
                durationMs = duration,
                isPlaying = playing,
                shuffle = shuffle,
                repeat = repeat,
                playbackSpeed = speed,
                players = playersList,
                activePlayerId = activePlayer,
                albumArtAvailable = artAvailable,
                albumArtBitmap = currentArt
            ))

            // If album art is available and we don't have it yet, request it
            if (artAvailable && currentArt == null && title.isNotEmpty()) {
                requestAlbumArt(connection)
            }
        } catch (e: Exception) {
            Logger.e("MediaPlugin", "Error parsing media state: ${e.message}", e)
        }
    }

    private fun requestAlbumArt(connection: DeviceConnection) {
        connection.send(Packet(type = PacketType.MEDIA_ALBUMART))
    }

    private fun receiveAlbumArt(connection: DeviceConnection, packet: Packet) {
        if (packet.payloadPort <= 0 || packet.payloadSize <= 0) return

        val expected = _sessions.value[connection] ?: return
        val host = connection.socket.inetAddress.hostAddress ?: return
        val transferId = packet.body["transferId"]?.jsonPrimitive?.content ?: "art_${System.currentTimeMillis()}"

        fileTransferManager.receivePayload(
            transferId = transferId,
            host = host,
            port = packet.payloadPort,
            fileName = "album_art_$transferId.jpg",
            expectedBytes = packet.payloadSize,
            expectedChecksum = packet.payloadChecksum,
            peer = connection, packetType = PacketType.MEDIA_ALBUMART,
            onProgress = {},
            onComplete = { file ->
                if (file != null && file.exists()) {
                    try {
                        val bitmap = BitmapFactory.decodeFile(file.absolutePath)
                        synchronized(this@MediaPlugin) {
                            val current = _sessions.value[connection]
                            if (current != null && current.activePlayerId == expected.activePlayerId &&
                                current.title == expected.title && current.artist == expected.artist && current.albumArtAvailable) {
                                publish(connection, current.copy(albumArtBitmap = bitmap))
                            }
                        }
                        file.delete()
                    } catch (e: Exception) {
                        Logger.w("MediaPlugin", "Failed to decode album art: ${e.message}")
                    }
                }
            }
        )
    }

    // --- Outgoing Commands to PC ---

    fun sendCommand(deviceId: String, action: String, value: Any? = null) {
        val body = buildJsonObject {
            put("action", action)
            when (value) {
                is String -> put("value", value)
                is Number -> put("value", value)
                is Boolean -> put("value", value)
            }
        }
        connectionManager.send(deviceId, Packet(type = PacketType.MEDIA_COMMAND, body = body))
    }

    fun play(deviceId: String) = sendCommand(deviceId, "play")
    fun pause(deviceId: String) = sendCommand(deviceId, "pause")
    fun togglePlayPause(deviceId: String) = sendCommand(deviceId, "toggle")
    fun stop(deviceId: String) = sendCommand(deviceId, "stop")
    fun next(deviceId: String) = sendCommand(deviceId, "next")
    fun previous(deviceId: String) = sendCommand(deviceId, "previous")
    fun seek(deviceId: String, positionMs: Long) = sendCommand(deviceId, "seek", positionMs)
    fun seekBy(deviceId: String, deltaMs: Long) = sendCommand(deviceId, "seekby", deltaMs)
    fun setShuffle(deviceId: String, active: Boolean) = sendCommand(deviceId, "shuffle", active)
    fun setRepeat(deviceId: String, mode: String) = sendCommand(deviceId, "repeat", mode)
    fun setPlaybackSpeed(deviceId: String, speed: Double) = sendCommand(deviceId, "speed", speed)
    fun selectPlayer(deviceId: String, playerId: String) = sendCommand(deviceId, "selectPlayer", playerId)
    fun requestState(deviceId: String) = connectionManager.send(deviceId, Packet(type = PacketType.MEDIA_REQUEST))

    // --- Report Phone Media State to PC ---

    fun reportPhoneMediaState(title: String, artist: String, album: String, app: String, isPlaying: Boolean, pos: Long, dur: Long) {
        val body = buildJsonObject {
            put("title", title)
            put("artist", artist)
            put("album", album)
            put("app", app)
            put("playing", isPlaying)
            put("position", pos)
            put("duration", dur)
            put("albumArtAvailable", false)
        }
        connectionManager.broadcast(Packet(type = PacketType.MEDIA_STATE, body = body))
    }

    override suspend fun shutdown() {
        _sessions.value = emptyMap()
    }
}
