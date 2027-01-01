package com.linkdeck.plugins

import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.PixelFormat
import android.hardware.display.VirtualDisplay
import android.media.Image
import android.media.ImageReader
import android.media.projection.MediaProjection
import android.media.projection.MediaProjectionManager
import android.os.Handler
import android.os.HandlerThread
import com.linkdeck.protocol.ConnectionManager
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import com.linkdeck.protocol.TlsSocketFactory
import com.linkdeck.service.RemoteInputAccessibilityService
import com.linkdeck.service.RemoteKeyboardInputMethod
import com.linkdeck.util.Logger
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.floatOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put
import java.io.DataInputStream
import java.io.DataOutputStream
import java.net.InetAddress
import java.net.InetSocketAddress
import java.nio.ByteBuffer
import java.nio.ByteOrder
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket
import android.hardware.display.DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR

enum class ScreenShareStatus {
    IDLE, WAITING_FOR_PC, WAITING_FOR_PERMISSION, SHARING_PHONE, VIEWING_PC, ERROR
}

data class ScreenFrame(val bitmap: Bitmap, val sourceWidth: Int, val sourceHeight: Int)

/**
 * Bidirectional screen mirror over a separate pinned TLS stream. JSON on the existing
 * LinkDeck connection is reserved for negotiation and remote input so video cannot
 * flood the normal command queue.
 */
class ScreenSharePlugin(
    private val context: Context,
    private val scope: CoroutineScope,
    private val connectionManager: ConnectionManager,
    private val tlsSocketFactory: TlsSocketFactory
) : Plugin {
    override val name: String = "screen"
    override val packetTypePrefix: String = "linkdeck.screen."

    private val lock = Any()
    private var session: Session? = null
    private val _owner = MutableStateFlow<String?>(null)
    val owner = _owner.asStateFlow()

    private fun permitted(connection: DeviceConnection) =
        connection.allows(PacketType.SCREEN_SHARE_REQUEST, true) &&
            connection.allows(PacketType.SCREEN_SHARE_ACCEPT, false)

    private fun live(active: Session) = synchronized(lock) {
        session === active && permitted(active.connection)
    }
    private val _latestFrame = MutableStateFlow<ScreenFrame?>(null)
    val latestFrame: StateFlow<ScreenFrame?> = _latestFrame.asStateFlow()
    private val _status = MutableStateFlow(ScreenShareStatus.IDLE)
    val status: StateFlow<ScreenShareStatus> = _status.asStateFlow()
    private val _statusMessage = MutableStateFlow("Ready")
    val statusMessage: StateFlow<String> = _statusMessage.asStateFlow()
    private val _localInputAllowed = MutableStateFlow(false)
    val localInputAllowed: StateFlow<Boolean> = _localInputAllowed.asStateFlow()

    override suspend fun initialize() {
        scope.launch {
            combine(connectionManager.activeConnections, connectionManager.pairingManager.pairedDevices) { _, _ ->
                synchronized(lock) { session }
            }.collect { active ->
                if (active != null && !live(active)) stopSession(active, false, "Screen access ended")
            }
        }
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        val active = synchronized(lock) { session } ?: return
        if (active.connection !== connection || !live(active)) return
        when (packet.type) {
            PacketType.SCREEN_SHARE_ACCEPT -> handleAccepted(active, packet)
            PacketType.SCREEN_SHARE_REJECT -> stopSession(active, false, "PC declined screen sharing")
            PacketType.SCREEN_SHARE_STOP -> stopSession(active, false, "Screen sharing stopped by PC")
            PacketType.SCREEN_SHARE_CONTROL -> {
                val allowed = packet.body["allowRemoteInput"]?.jsonPrimitive?.content?.toBooleanStrictOrNull() ?: false
                if (active.accepted) active.peerAllowsInput = allowed
                Logger.i("ScreenShare", "PC remote-input permission: $allowed")
            }
            PacketType.SCREEN_SHARE_INPUT -> handleRemoteInput(active, packet)
        }
    }

    /** Start viewing a consented PC desktop. The phone opens a TLS listener first. */
    fun requestPcScreen(deviceId: String) {
        val connection = connectionManager.activeConnections.value[deviceId]
        if (synchronized(lock) { session != null }) return
        if (connection == null || !permitted(connection)) {
            setStatus(ScreenShareStatus.ERROR, "Connect the PC and allow screen sharing in both directions")
            return
        }
        stopShare(notifyPeer = false, "")
        try {
            val listener = createListener(connection.remoteFingerprint)
            val newSession = Session(deviceId, connection, Direction.PC_TO_PHONE, listener = listener)
            synchronized(lock) { session = newSession; _owner.value = deviceId }
            setStatus(ScreenShareStatus.WAITING_FOR_PC, "Waiting for PC approval…")
            armRequestTimeout(newSession)
            if (!connection.send(
                Packet(
                    type = PacketType.SCREEN_SHARE_REQUEST,
                    body = buildJsonObject {
                        put("direction", "pc_to_phone")
                        put("port", listener.localPort)
                    }
                )
            )) stopSession(newSession, false, "Could not send screen request")
        } catch (e: Exception) {
            Logger.e("ScreenShare", "Could not start PC screen request: ${e.message}", e)
            stopShare(notifyPeer = false, "Could not open a secure video listener")
        }
    }

    /** Called only after Android's system screen-capture consent dialog is accepted. */
    fun startPhoneScreen(deviceId: String, resultCode: Int, resultData: Intent) {
        val connection = connectionManager.activeConnections.value[deviceId]
        if (synchronized(lock) { session != null }) return
        if (connection == null || !permitted(connection)) {
            setStatus(ScreenShareStatus.ERROR, "Connect the PC and allow screen sharing in both directions")
            return
        }
        stopShare(notifyPeer = false, "")
        var requestedProjection: MediaProjection? = null
        try {
            val manager = context.getSystemService(Context.MEDIA_PROJECTION_SERVICE) as MediaProjectionManager
            (context as? com.linkdeck.service.LinkDeckService)?.enterScreenCaptureForeground()
            val projection = manager.getMediaProjection(resultCode, resultData)
                ?: throw IllegalStateException("Android did not grant screen capture")
            requestedProjection = projection
            val metrics = context.resources.displayMetrics
            val newSession = Session(
                deviceId = deviceId,
                connection = connection,
                direction = Direction.PHONE_TO_PC,
                projection = projection,
                sourceWidth = metrics.widthPixels,
                sourceHeight = metrics.heightPixels
            )
            newSession.projectionCallback = object : MediaProjection.Callback() {
                override fun onStop() {
                    if (synchronized(lock) { session === newSession }) {
                        stopSession(newSession, true, "Screen capture ended")
                    }
                }
            }
            projection.registerCallback(newSession.projectionCallback!!, Handler(context.mainLooper))
            synchronized(lock) { session = newSession; _owner.value = deviceId }
            setStatus(ScreenShareStatus.WAITING_FOR_PC, "Waiting for PC approval…")
            armRequestTimeout(newSession)
            if (!connection.send(
                Packet(
                    type = PacketType.SCREEN_SHARE_REQUEST,
                    body = buildJsonObject {
                        put("direction", "phone_to_pc")
                        put("sourceWidth", metrics.widthPixels)
                        put("sourceHeight", metrics.heightPixels)
                    }
                )
            )) stopSession(newSession, false, "Could not send screen request")
        } catch (e: Exception) {
            Logger.e("ScreenShare", "Could not prepare phone screen share: ${e.message}", e)
            try { requestedProjection?.stop() } catch (_: Exception) { }
            (context as? com.linkdeck.service.LinkDeckService)?.leaveScreenCaptureForeground()
            stopShare(notifyPeer = false, "Screen capture could not start")
        }
    }

    fun setLocalRemoteInputAllowed(allowed: Boolean) {
        val active = synchronized(lock) { session } ?: return
        if (!active.accepted || !live(active)) return
        active.localAllowsInput = allowed
        _localInputAllowed.value = allowed
        active.connection.send(
            Packet(
                type = PacketType.SCREEN_SHARE_CONTROL,
                body = buildJsonObject { put("allowRemoteInput", allowed) }
            )
        )
    }

    fun sendGesture(points: List<Pair<Float, Float>>) {
        val active = synchronized(lock) { session } ?: return
        if (!active.accepted || active.direction != Direction.PC_TO_PHONE || !live(active)) return
        if (!active.localAllowsInput || !active.peerAllowsInput || points.isEmpty()) return
        val limited = points.take(80)
        active.connection.send(
            Packet(
                type = PacketType.SCREEN_SHARE_INPUT,
                body = buildJsonObject {
                    put("action", "gesture")
                    put("points", kotlinx.serialization.json.JsonArray(limited.map { (x, y) ->
                        buildJsonObject { put("x", x.coerceIn(0f, 1f)); put("y", y.coerceIn(0f, 1f)) }
                    }))
                }
            )
        )
    }

    fun sendText(text: String) {
        val active = synchronized(lock) { session } ?: return
        if (!active.accepted || active.direction != Direction.PC_TO_PHONE || !live(active)) return
        if (!active.localAllowsInput || !active.peerAllowsInput || text.isBlank()) return
        active.connection.send(
            Packet(
                type = PacketType.SCREEN_SHARE_INPUT,
                body = buildJsonObject { put("action", "text"); put("text", text.take(2000)) }
            )
        )
    }

    fun sendKey(key: String) {
        val active = synchronized(lock) { session } ?: return
        if (!active.accepted || active.direction != Direction.PC_TO_PHONE || !live(active)) return
        if (!active.localAllowsInput || !active.peerAllowsInput) return
        active.connection.send(
            Packet(
                type = PacketType.SCREEN_SHARE_INPUT,
                body = buildJsonObject { put("action", "key"); put("key", key.take(24)) }
            )
        )
    }

    fun stopShare(notifyPeer: Boolean = true, message: String = "Ready") {
        stopSession(synchronized(lock) { session }, notifyPeer, message)
    }

    private fun stopSession(old: Session?, notifyPeer: Boolean, message: String) {
        synchronized(lock) {
            if (session !== old) return
            session = null
            _owner.value = null
        }
        old?.close()
        if (old?.projection != null) {
            (context as? com.linkdeck.service.LinkDeckService)?.leaveScreenCaptureForeground()
        }
        _latestFrame.value = null
        _localInputAllowed.value = false
        if (notifyPeer && old != null) old.connection.send(Packet(type = PacketType.SCREEN_SHARE_STOP))
        if (message.isEmpty()) {
            _status.value = ScreenShareStatus.IDLE
            _statusMessage.value = "Ready"
        } else {
            _status.value = if (message == "Ready") ScreenShareStatus.IDLE else ScreenShareStatus.ERROR
            _statusMessage.value = message
        }
    }

    private fun handleAccepted(active: Session, packet: Packet) {
        if (active.accepted) return
        val direction = packet.body["direction"]?.jsonPrimitive?.content ?: return
        active.peerAllowsInput = packet.body["allowRemoteInput"]?.jsonPrimitive?.content?.toBooleanStrictOrNull() ?: false
        when (direction) {
            "pc_to_phone" -> {
                if (active.direction != Direction.PC_TO_PHONE) {
                    stopSession(active, false, "PC accepted an unexpected screen-share direction")
                    return
                }
                active.accepted = true
                active.requestTimeoutJob?.cancel()
                active.receiveJob = scope.launch(Dispatchers.IO) { receiveFrames(active) }
                setStatus(ScreenShareStatus.VIEWING_PC, "Connected to PC screen")
            }
            "phone_to_pc" -> {
                if (active.direction != Direction.PHONE_TO_PC) {
                    stopSession(active, false, "PC accepted an unexpected screen-share direction")
                    return
                }
                active.accepted = true
                active.requestTimeoutJob?.cancel()
                val port = packet.body["port"]?.jsonPrimitive?.content?.toIntOrNull()
                    ?: return stopSession(active, false, "PC did not provide a video port")
                startPhoneFrameStream(active, port)
            }
            else -> stopSession(active, false, "PC sent an invalid screen-share response")
        }
    }

    private fun startPhoneFrameStream(active: Session, port: Int) {
        val projection = active.projection ?: return stopSession(active, false, "Screen-capture permission expired")
        val host = active.connection.socket.inetAddress.hostAddress ?: return stopSession(active, false, "Could not find the PC address")
        active.sendJob = scope.launch(Dispatchers.IO) {
            try {
                val socket = tlsSocketFactory.createClientSocket(host, port, active.connection.remoteFingerprint, timeoutMs = 15000)
                active.clientSocket = socket
                if (!live(active)) { socket.close(); return@launch }
                setStatus(ScreenShareStatus.SHARING_PHONE, "Sharing phone screen with PC")
                sendPhoneFrames(active, projection, socket)
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                Logger.e("ScreenShare", "Phone video stream failed: ${e.message}", e)
                stopSession(active, true, "Phone screen stream failed")
            }
        }
    }

    private suspend fun sendPhoneFrames(active: Session, projection: MediaProjection, socket: SSLSocket) {
        val metrics = context.resources.displayMetrics
        val scale = minOf(1f, 1280f / metrics.widthPixels, 720f / metrics.heightPixels)
        val width = (metrics.widthPixels * scale).toInt().coerceAtLeast(1)
        val height = (metrics.heightPixels * scale).toInt().coerceAtLeast(1)
        val reader = ImageReader.newInstance(metrics.widthPixels, metrics.heightPixels, PixelFormat.RGBA_8888, 3)
        val thread = HandlerThread("LinkDeckScreenCapture").apply { start() }
        val channel = Channel<Image>(Channel.CONFLATED) { image -> image.close() }
        active.imageReader = reader
        active.handlerThread = thread
        active.imageChannel = channel
        reader.setOnImageAvailableListener({ source ->
            val image = source.acquireLatestImage() ?: return@setOnImageAvailableListener
            channel.trySend(image)
        }, Handler(thread.looper))
        active.virtualDisplay = projection.createVirtualDisplay(
            "LinkDeck screen share", metrics.widthPixels, metrics.heightPixels,
            metrics.densityDpi, VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR, reader.surface, null, null
        ) ?: throw IllegalStateException("Could not create Android virtual display")

        val output = DataOutputStream(socket.outputStream)
        var lastFrameAt = 0L
        for (image in channel) {
            try {
                val now = System.currentTimeMillis()
                if (now - lastFrameAt < 90) continue
                val jpeg = encodeImage(image, width, height)
                if (!live(active)) return
                if (jpeg != null) {
                    writeFrame(output, jpeg, width, height)
                    lastFrameAt = now
                }
            } finally {
                image.close()
            }
        }
    }

    private suspend fun receiveFrames(active: Session) {
        val server = active.listener ?: return
        try {
            val socket = withContext(Dispatchers.IO) { server.accept() as SSLSocket }
            active.serverSocket = socket
            if (!live(active)) { socket.close(); return }
            val input = DataInputStream(socket.inputStream)
            setStatus(ScreenShareStatus.VIEWING_PC, "Connected to PC screen")
            while (scope.coroutineContext[Job]?.isActive != false && live(active)) {
                val frame = readFrame(input) ?: break
                val bitmap = BitmapFactory.decodeByteArray(frame.bytes, 0, frame.bytes.size) ?: continue
                synchronized(lock) {
                    if (!live(active)) return
                    _latestFrame.value = ScreenFrame(bitmap, frame.width, frame.height)
                }
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            if (synchronized(lock) { session === active }) {
                Logger.e("ScreenShare", "PC video stream failed: ${e.message}", e)
                stopSession(active, true, "PC screen stream disconnected")
            }
        }
    }

    private fun handleRemoteInput(active: Session, packet: Packet) {
        if (!active.accepted || active.direction != Direction.PHONE_TO_PC || !live(active)) return
        if (!active.localAllowsInput || !active.peerAllowsInput) return
        val action = packet.body["action"]?.jsonPrimitive?.content ?: return
        when (action) {
            "gesture" -> {
                val points = packet.body["points"]?.jsonArray?.mapNotNull { element ->
                    val obj = element.jsonObject
                    val x = obj["x"]?.jsonPrimitive?.floatOrNull
                    val y = obj["y"]?.jsonPrimitive?.floatOrNull
                    if (x != null && y != null) x.coerceIn(0f, 1f) to y.coerceIn(0f, 1f) else null
                } ?: return
                RemoteInputAccessibilityService.dispatchRemoteGesture(points, active.sourceWidth, active.sourceHeight)
            }
            "text" -> {
                val text = packet.body["text"]?.jsonPrimitive?.content ?: return
                RemoteKeyboardInputMethod.commitRemoteText(text.take(2000))
            }
            "key" -> {
                val key = packet.body["key"]?.jsonPrimitive?.content ?: return
                RemoteKeyboardInputMethod.sendRemoteKey(key)
            }
        }
    }

    private fun createListener(expectedFingerprint: String?): SSLServerSocket {
        for (port in STREAM_PORT_MIN..STREAM_PORT_MAX) {
            try {
                return tlsSocketFactory.createServerSocket(port, InetAddress.getByName("0.0.0.0"), expectedFingerprint)
            } catch (_: Exception) { }
        }
        throw IllegalStateException("No free screen stream port in $STREAM_PORT_MIN-$STREAM_PORT_MAX")
    }

    private fun armRequestTimeout(active: Session) {
        active.requestTimeoutJob?.cancel()
        active.requestTimeoutJob = scope.launch {
            delay(30_000)
            if (synchronized(lock) { session === active }) {
                stopSession(active, true, "The PC did not respond to the screen-share request")
            }
        }
    }

    private fun encodeImage(image: Image, targetWidth: Int, targetHeight: Int): ByteArray? {
        return try {
            val plane = image.planes[0]
            val pixelStride = plane.pixelStride
            val rowPadding = plane.rowStride - pixelStride * image.width
            val padded = Bitmap.createBitmap(
                image.width + rowPadding / pixelStride,
                image.height,
                Bitmap.Config.ARGB_8888
            )
            padded.copyPixelsFromBuffer(plane.buffer)
            val cropped = Bitmap.createBitmap(padded, 0, 0, image.width, image.height)
            val scaled = Bitmap.createScaledBitmap(cropped, targetWidth, targetHeight, true)
            val output = java.io.ByteArrayOutputStream()
            var quality = 55
            do {
                output.reset()
                scaled.compress(Bitmap.CompressFormat.JPEG, quality, output)
                quality -= 10
            } while (output.size() > MAX_FRAME_BYTES && quality >= 25)
            padded.recycle()
            if (cropped !== padded) cropped.recycle()
            if (scaled !== cropped) scaled.recycle()
            output.toByteArray().takeIf { it.size <= MAX_FRAME_BYTES }
        } catch (e: Exception) {
            Logger.w("ScreenShare", "Could not encode Android frame: ${e.message}")
            null
        }
    }

    private fun writeFrame(output: DataOutputStream, jpeg: ByteArray, width: Int, height: Int) {
        output.writeInt(jpeg.size)
        output.writeShort(width)
        output.writeShort(height)
        output.write(jpeg)
        output.flush()
    }

    private fun readFrame(input: DataInputStream): VideoFrame? {
        val size = try { input.readInt() } catch (_: java.io.EOFException) { return null }
        val width = input.readUnsignedShort()
        val height = input.readUnsignedShort()
        if (size !in 1..MAX_FRAME_BYTES || width !in 1..4096 || height !in 1..4096) {
            throw IllegalStateException("Invalid screen frame size or dimensions")
        }
        val bytes = ByteArray(size)
        input.readFully(bytes)
        return VideoFrame(bytes, width, height)
    }

    private fun setStatus(status: ScreenShareStatus, message: String) {
        _status.value = status
        _statusMessage.value = message
    }

    override suspend fun shutdown() {
        stopShare(notifyPeer = false)
    }

    private enum class Direction { PC_TO_PHONE, PHONE_TO_PC }
    private data class VideoFrame(val bytes: ByteArray, val width: Int, val height: Int)

    private class Session(
        val deviceId: String,
        val connection: DeviceConnection,
        val direction: Direction,
        val listener: SSLServerSocket? = null,
        val projection: MediaProjection? = null,
        val sourceWidth: Int = 0,
        val sourceHeight: Int = 0
    ) {
        @Volatile var accepted = false
        @Volatile var localAllowsInput = false
        @Volatile var peerAllowsInput = false
        @Volatile var clientSocket: SSLSocket? = null
        @Volatile var serverSocket: SSLSocket? = null
        @Volatile var imageReader: ImageReader? = null
        @Volatile var virtualDisplay: VirtualDisplay? = null
        @Volatile var handlerThread: HandlerThread? = null
        @Volatile var imageChannel: Channel<Image>? = null
        @Volatile var projectionCallback: MediaProjection.Callback? = null
        @Volatile var receiveJob: Job? = null
        @Volatile var sendJob: Job? = null
        @Volatile var requestTimeoutJob: Job? = null

        fun close() {
            receiveJob?.cancel()
            sendJob?.cancel()
            requestTimeoutJob?.cancel()
            try { listener?.close() } catch (_: Exception) { }
            try { clientSocket?.close() } catch (_: Exception) { }
            try { serverSocket?.close() } catch (_: Exception) { }
            imageChannel?.close()
            try { virtualDisplay?.release() } catch (_: Exception) { }
            try { imageReader?.close() } catch (_: Exception) { }
            try {
                projectionCallback?.let { projection?.unregisterCallback(it) }
                projection?.stop()
            } catch (_: Exception) { }
            try { handlerThread?.quitSafely() } catch (_: Exception) { }
        }
    }

    companion object {
        private const val STREAM_PORT_MIN = 17251
        private const val STREAM_PORT_MAX = 17260
        private const val MAX_FRAME_BYTES = 512 * 1024
    }
}
