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
import android.os.SystemClock
import kotlinx.coroutines.coroutineScope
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

    private val _frameRate = MutableStateFlow(0)
    val frameRate = _frameRate.asStateFlow()
    private val _peerControl = MutableStateFlow(false)
    val peerControl = _peerControl.asStateFlow()
    private val _audioState = MutableStateFlow("")
    val audioState = _audioState.asStateFlow()
    private val _route = MutableStateFlow<MirrorAudioRoute?>(null)
    val route = _route.asStateFlow()

    fun routeSound(target: PlaybackTarget, delayMs: Int) {
        val active = synchronized(lock) { session } ?: return
        val id = active.audioSession ?: return
        val old = _route.value ?: return
        if (!live(active) || old.pending) return
        val next = MirrorAudioRoute(target, delayMs.coerceIn(0, 500))
        val request = ++active.routeRequest
        active.requestedTarget = target
        _route.value = old.copy(pending = true, warning = null)
        if (!active.connection.send(Packet(type = PacketType.SCREEN_SHARE_CONTROL, body = buildJsonObject {
                put("audioSession", id)
                put("audioRoute", target.name)
                put("delayMs", next.appliedDelay)
                put("routeRequest", request)
            }))) {
            _route.value = old.copy(warning = "Check the PC connection.")
            return
        }
        scope.launch {
            delay(3500)
            if (live(active) && active.routeRequest == request && _route.value?.pending == true)
                _route.value = old.copy(warning = "No reply from Windows. Choose a speaker again.")
        }
    }

    private fun onAudioRoute(active: Session, packet: Packet) {
        val id = active.audioSession ?: return
        if (packet.body["audioSession"]?.jsonPrimitive?.content != id) return
        val request = packet.body["routeRequest"]?.jsonPrimitive?.content?.toLongOrNull() ?: return
        val target = PlaybackTarget.entries.firstOrNull { it.name == packet.body["audioRoute"]?.jsonPrimitive?.content } ?: return
        val delay = packet.body["delayMs"]?.jsonPrimitive?.content?.toIntOrNull()?.takeIf { it in 0..500 } ?: return
        synchronized(lock) {
            val old = _route.value ?: return
            if (session !== active || !old.pending || request != active.routeRequest) return
            if (packet.body["routeDenied"]?.jsonPrimitive?.content == "true") {
                _route.value = old.copy(pending = false, warning = "Check Volume access in Windows Device privacy.")
                return
            }
            if (target != active.requestedTarget) return
            val changed = active.mediaMute?.apply(target == PlaybackTarget.PC) ?: true
            val warning = if (changed) null else "Android couldn’t change phone media mute. Check the media volume."
            _route.value = MirrorAudioRoute(target, if (target == PlaybackTarget.BOTH) delay else old.delayMs, warning = warning)
        }
    }

    override suspend fun initialize() {
        scope.launch {
            combine(connectionManager.activeConnections, connectionManager.pairingManager.pairedDevices) { _, _ ->
                synchronized(lock) { session }
            }.collect { active ->
                if (active != null && !live(active)) stopSession(active, false, "Screen access ended")
                else if (active != null && active.localAllowsInput &&
                    !active.connection.allows(PacketType.SCREEN_SHARE_INPUT, active.direction == Direction.PC_TO_PHONE))
                    setLocalRemoteInputAllowed(false)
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
                if ("audioRoute" in packet.body) return onAudioRoute(active, packet)
                val allowed = packet.body["allowRemoteInput"]?.jsonPrimitive?.content?.toBooleanStrictOrNull() ?: return
                if (active.accepted) {
                    active.peerAllowsInput = allowed
                    _peerControl.value = allowed
                    if (!allowed) active.phonePointer?.let(RemoteInputAccessibilityService::release)
                    if (!allowed && active.direction == Direction.PC_TO_PHONE) setLocalRemoteInputAllowed(false)
                }
                Logger.i("ScreenShare", "PC remote-input permission: $allowed")
            }
            PacketType.SCREEN_SHARE_INPUT -> handleRemoteInput(active, packet)
        }
    }

    /** Start viewing a consented PC desktop. The phone opens a TLS listener first. */
    fun requestPcScreen(deviceId: String, sound: Boolean = false) {
        val connection = connectionManager.activeConnections.value[deviceId]
        if (synchronized(lock) { session != null }) return
        if (connection == null || !permitted(connection)) {
            setStatus(ScreenShareStatus.ERROR, "Connect the PC and allow screen sharing in both directions")
            return
        }
        stopShare(notifyPeer = false, "")
        try {
            val listener = createListener(connection.remoteFingerprint)
            val audio = try {
                if (sound) ScreenAudioChannel(createListener(connection.remoteFingerprint)) else null
            } catch (error: Exception) { listener.close(); throw error }
            val newSession = Session(deviceId, connection, Direction.PC_TO_PHONE, listener = listener, audio = audio)
            synchronized(lock) { session = newSession; _owner.value = deviceId }
            setStatus(ScreenShareStatus.WAITING_FOR_PC, "Waiting for PC approval…")
            armRequestTimeout(newSession)
            if (!connection.send(
                Packet(
                    type = PacketType.SCREEN_SHARE_REQUEST,
                    body = buildJsonObject {
                        put("direction", "pc_to_phone")
                        put("port", listener.localPort)
                        if (audio != null) {
                            put("audioPort", audio.port)
                            put("audioTicket", audio.ticket)
                        }
                    }
                )
            )) stopSession(newSession, false, "Could not send screen request")
        } catch (e: Exception) {
            Logger.e("ScreenShare", "Could not start PC screen request: ${e.message}", e)
            stopShare(notifyPeer = false, "Could not open a secure video listener")
        }
    }

    /** Called only after Android's system screen-capture consent dialog is accepted. */
    fun startPhoneScreen(deviceId: String, resultCode: Int, resultData: Intent, sound: Boolean = false) {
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
            val size = displaySize()
            val audio = if (sound && android.os.Build.VERSION.SDK_INT >= 29 &&
                context.checkSelfPermission(android.Manifest.permission.RECORD_AUDIO) == android.content.pm.PackageManager.PERMISSION_GRANTED)
                runCatching { ScreenAudioChannel(createListener(connection.remoteFingerprint)) }.getOrNull() else null
            if (sound && audio == null) _audioState.value = "Phone sound unavailable · sharing video only"
            val newSession = Session(
                deviceId = deviceId,
                connection = connection,
                direction = Direction.PHONE_TO_PC,
                projection = projection,
                mediaMute = if (audio == null) null else ShareMute.media(context.getSystemService(android.media.AudioManager::class.java)),
                audio = audio,
                sourceWidth = size.width,
                sourceHeight = size.height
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
                        if (audio != null) {
                            put("audioPort", audio.port)
                            put("audioTicket", audio.ticket)
                        }
                        put("sourceWidth", size.width)
                        put("sourceHeight", size.height)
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
        if (allowed && !active.connection.allows(PacketType.SCREEN_SHARE_INPUT, active.direction == Direction.PC_TO_PHONE)) {
            _statusMessage.value = "Enable Input for this device in Device privacy"
            return
        }
        if (!allowed) cancelPointer(active)
        if (active.direction == Direction.PHONE_TO_PC) {
            active.phonePointer?.let(RemoteInputAccessibilityService::release)
            active.phonePointer = if (allowed) java.util.UUID.randomUUID().toString().replace("-", "") else null
        }
        active.localAllowsInput = allowed
        _localInputAllowed.value = allowed
        active.connection.send(
            Packet(
                type = PacketType.SCREEN_SHARE_CONTROL,
                body = buildJsonObject {
                    put("allowRemoteInput", allowed)
                    active.phonePointer?.let { put("pointerSession", it) }
                }
            )
        )
    }

    private fun cancelPointer(active: Session) {
        active.pointerLoop?.cancel()
        active.pointerLoop = null
        active.pointerPosition = null
    }

    // Move packets are sampled separately. Transitions are sent immediately and
    // a stationary hold refreshes the PC watchdog until release or cancellation.
    fun beginPointer(point: Pair<Float, Float>, frameWidth: Int, frameHeight: Int): Boolean {
        val active = synchronized(lock) { session } ?: return false
        if (active.pointerId == null || active.direction != Direction.PC_TO_PHONE) return false
        cancelPointer(active)
        active.pointerWidth = frameWidth
        active.pointerHeight = frameHeight
        if (!sendPointer(active, "down", point)) return true
        active.pointerPosition = point
        active.pointerLoop = scope.launch(Dispatchers.Main) {
            var last = point
            var sentAt = SystemClock.uptimeMillis()
            while (isActive) {
                delay(25)
                val next = active.pointerPosition ?: break
                val now = SystemClock.uptimeMillis()
                if (next != last || now - sentAt >= 400) {
                    if (!sendPointer(active, "move", next)) break
                    last = next
                    sentAt = now
                }
            }
        }
        return true
    }

    fun movePointer(point: Pair<Float, Float>) {
        val active = synchronized(lock) { session } ?: return
        if (active.pointerPosition != null) active.pointerPosition = point
    }

    fun endPointer(point: Pair<Float, Float>?) {
        val active = synchronized(lock) { session } ?: return
        val last = active.pointerPosition ?: return
        cancelPointer(active)
        sendPointer(active, if (point == null) "cancel" else "up", point ?: last)
    }

    private fun sendPointer(active: Session, phase: String, point: Pair<Float, Float>): Boolean {
        if (!live(active) || !active.localAllowsInput || !active.peerAllowsInput) return false
        return active.connection.send(Packet(type = PacketType.SCREEN_SHARE_INPUT, body = buildJsonObject {
            put("action", "pointer")
            put("session", active.pointerId!!)
            put("phase", phase)
            put("frameWidth", active.pointerWidth)
            put("frameHeight", active.pointerHeight)
            put("x", point.first)
            put("y", point.second)
        }))
    }

    fun sendGesture(points: List<Pair<Float, Float>>) {
        val active = synchronized(lock) { session } ?: return
        if (!active.accepted || active.direction != Direction.PC_TO_PHONE || !live(active)) return
        if (!active.localAllowsInput || !active.peerAllowsInput || points.isEmpty()) return
        val limited = MirrorGeometry.sample(points)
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
        _frameRate.value = 0
        _peerControl.value = false
        _audioState.value = ""
        _route.value = null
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
        active.audioSession = packet.body["audioSession"]?.jsonPrimitive?.content?.takeIf { it.length == 32 }
        val direction = packet.body["direction"]?.jsonPrimitive?.content ?: return
        active.peerAllowsInput = packet.body["allowRemoteInput"]?.jsonPrimitive?.content?.toBooleanStrictOrNull() ?: false
        _peerControl.value = active.peerAllowsInput
        when (direction) {
            "pc_to_phone" -> {
                if (active.direction != Direction.PC_TO_PHONE) {
                    stopSession(active, false, "PC accepted an unexpected screen-share direction")
                    return
                }
                active.accepted = true
                active.requestTimeoutJob?.cancel()
                active.pointerId = packet.body["pointerSession"]?.jsonPrimitive?.content?.takeIf { it.length == 32 }
                active.audio?.let { audio ->
                    if (packet.body["audio"]?.jsonPrimitive?.content == "true") startAudio(active, audio)
                    else {
                        audio.close()
                        _audioState.value = "Sound off · allow PC audio in Windows Device privacy"
                    }
                }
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
                if (port !in STREAM_PORT_MIN..STREAM_PORT_MAX) return stopSession(active, true, "Invalid screen port")
                active.audio?.let { audio ->
                    if (packet.body["audio"]?.jsonPrimitive?.content == "true") startAudio(active, audio)
                    else {
                        audio.close()
                        _audioState.value = "PC did not accept phone sound"
                    }
                }
                startPhoneFrameStream(active, port)
            }
            else -> stopSession(active, false, "PC sent an invalid screen-share response")
        }
    }

    private fun startAudio(active: Session, audio: ScreenAudioChannel) {
        _audioState.value = "Connecting sound…"
        active.audioJob = scope.launch(Dispatchers.IO) {
            try {
                fun ready(message: String) = synchronized(lock) {
                    if (session === active) {
                        _audioState.value = message
                        if (active.audioSession != null) _route.value = MirrorAudioRoute()
                    }
                }
                if (active.direction == Direction.PHONE_TO_PC)
                    audio.send(checkNotNull(active.projection), { live(active) }) { ready("Streaming phone sound to PC") }
                else audio.play({ live(active) }) { ready("PC audio on") }
            } catch (e: Exception) {
                if (live(active)) Logger.w("ScreenShare", "Audio ended (${e.javaClass.simpleName})")
            } finally {
                audio.close()
                synchronized(lock) {
                    if (session === active) {
                        active.mediaMute?.apply(false)
                        _route.value = null
                        _audioState.value = "Audio unavailable · video only"
                    }
                }
            }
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

    @Suppress("DEPRECATION")
    private fun displaySize(): android.util.Size {
        val manager = context.getSystemService(Context.WINDOW_SERVICE) as android.view.WindowManager
        if (android.os.Build.VERSION.SDK_INT >= 30) {
            val bounds = manager.maximumWindowMetrics.bounds
            return android.util.Size(bounds.width(), bounds.height())
        }
        val metrics = android.util.DisplayMetrics()
        manager.defaultDisplay.getRealMetrics(metrics)
        return android.util.Size(metrics.widthPixels, metrics.heightPixels)
    }

    private suspend fun sendPhoneFrames(active: Session, projection: MediaProjection, socket: SSLSocket) {
        socket.tcpNoDelay = true
        socket.sendBufferSize = 128 * 1024
        val thread = HandlerThread("LinkDeckScreenCapture").apply { start() }
        val channel = Channel<Image>(Channel.CONFLATED) { image -> image.close() }
        active.handlerThread = thread
        active.imageChannel = channel
        val handler = Handler(thread.looper)
        fun configure(size: android.util.Size) {
            val scale = minOf(1f, 1280f / maxOf(size.width, size.height))
            val width = (size.width * scale).toInt().coerceAtLeast(1)
            val height = (size.height * scale).toInt().coerceAtLeast(1)
            val dpi = (context.resources.displayMetrics.densityDpi * scale).toInt().coerceAtLeast(1)
            val reader = ImageReader.newInstance(width, height, PixelFormat.RGBA_8888, 4)
            synchronized(active) {
                if (!live(active)) { reader.close(); return }
                val previous = active.imageReader
                active.imageReader = reader
                active.sourceWidth = size.width
                active.sourceHeight = size.height
                reader.setOnImageAvailableListener({ source ->
                    if (source !== active.imageReader) return@setOnImageAvailableListener
                    val image = try { source.acquireLatestImage() } catch (_: IllegalStateException) { null }
                    if (image != null && channel.trySend(image).isFailure) image.close()
                }, handler)
                val display = active.virtualDisplay
                if (display == null) {
                    active.virtualDisplay = projection.createVirtualDisplay(
                        "LinkDeck screen share", width, height, dpi, VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR, reader.surface, null, null
                    ) ?: throw IllegalStateException("Could not create Android virtual display")
                } else {
                    try {
                        display.resize(width, height, dpi)
                        display.surface = reader.surface
                    } finally { previous?.close() }
                }
            }
        }
        configure(displaySize())
        val output = DataOutputStream(socket.outputStream.buffered(16 * 1024))
        val encoder = PhoneFrameEncoder()
        val pacing = MirrorPacing()
        var sizeCheck = 0L
        try {
            for (image in channel) {
                val now = SystemClock.elapsedRealtime()
                val ready = try {
                    if (now - sizeCheck >= 250) {
                        sizeCheck = now
                        val size = displaySize()
                        if (size.width != active.sourceWidth || size.height != active.sourceHeight) {
                            active.phonePointer?.let(RemoteInputAccessibilityService::release)
                            configure(size)
                            continue
                        }
                    }
                    val width = active.imageReader?.width ?: break
                    val height = active.imageReader?.height ?: break
                    if (image.width != width || image.height != height) continue
                    encoder.encode(image, pacing.quality)
                } finally {
                    image.close()
                }
                if (!live(active)) return
                val bytes = if (ready) encoder.write(output) else 0
                delay(pacing.afterFrame(SystemClock.elapsedRealtime() - now, bytes))
            }
        } finally {
            encoder.close()
        }
    }

    private suspend fun receiveFrames(active: Session) {
        val server = active.listener ?: return
        try {
            server.soTimeout = 15000
            val socket = withContext(Dispatchers.IO) { server.accept() as SSLSocket }
            active.serverSocket = socket
            server.close()
            socket.tcpNoDelay = true
            socket.soTimeout = 15000
            if (!live(active)) { socket.close(); return }
            val input = DataInputStream(socket.inputStream)
            setStatus(ScreenShareStatus.VIEWING_PC, "Connected to PC screen")
            coroutineScope {
                val frames = Channel<VideoFrame>(Channel.CONFLATED)
                val decoder = launch(Dispatchers.Default) {
                    var start = SystemClock.elapsedRealtime()
                    var count = 0
                    val size = BitmapFactory.Options().apply { inJustDecodeBounds = true }
                    val decode = BitmapFactory.Options().apply { inPreferredConfig = Bitmap.Config.RGB_565 }
                    for (frame in frames) {
                        BitmapFactory.decodeByteArray(frame.bytes, 0, frame.bytes.size, size)
                        if (size.outWidth != frame.width || size.outHeight != frame.height) continue
                        val bitmap = BitmapFactory.decodeByteArray(frame.bytes, 0, frame.bytes.size, decode) ?: continue
                        bitmap.prepareToDraw()
                        synchronized(lock) {
                            if (!live(active)) { bitmap.recycle(); return@launch }
                            _latestFrame.value = ScreenFrame(bitmap, frame.width, frame.height)
                            count++
                            val now = SystemClock.elapsedRealtime()
                            if (now - start >= 1000) {
                                _frameRate.value = (1000L * count / (now - start)).toInt()
                                count = 0
                                start = now
                            }
                        }
                    }
                }
                try {
                    while (isActive && live(active)) frames.trySend(readFrame(input) ?: break)
                } finally { frames.close(); decoder.cancel() }
            }
            stopSession(active, false, "PC screen stream ended")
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
            "pointer" -> {
                val id = active.phonePointer ?: return
                if (packet.body["session"]?.jsonPrimitive?.content != id) return
                val phase = packet.body["phase"]?.jsonPrimitive?.content ?: return
                val reader = active.imageReader ?: return
                if (phase != "cancel" && ("frameWidth" in packet.body || "frameHeight" in packet.body) &&
                    (packet.body["frameWidth"]?.jsonPrimitive?.content?.toIntOrNull() != reader.width ||
                     packet.body["frameHeight"]?.jsonPrimitive?.content?.toIntOrNull() != reader.height)) {
                    RemoteInputAccessibilityService.release(id)
                    return
                }
                val x = packet.body["x"]?.jsonPrimitive?.floatOrNull ?: return
                val y = packet.body["y"]?.jsonPrimitive?.floatOrNull ?: return
                RemoteInputAccessibilityService.remotePointer(id, phase, x, y, active.sourceWidth, active.sourceHeight) {
                    live(active) && active.localAllowsInput && active.peerAllowsInput && active.phonePointer == id && active.imageReader === reader &&
                        active.connection.allows(PacketType.SCREEN_SHARE_INPUT, false)
                }
            }
            "gesture" -> {
                val points = packet.body["points"]?.jsonArray?.take(80)?.map { element ->
                    val obj = element.jsonObject
                    val x = obj["x"]?.jsonPrimitive?.floatOrNull
                    val y = obj["y"]?.jsonPrimitive?.floatOrNull
                    if (x == null || y == null || x !in 0f..1f || y !in 0f..1f) return
                    x to y
                } ?: return
                val duration = packet.body["durationMs"]?.jsonPrimitive?.content?.toLongOrNull()
                RemoteInputAccessibilityService.dispatchRemoteGesture(points, active.sourceWidth, active.sourceHeight, duration) {
                    live(active) && active.localAllowsInput && active.peerAllowsInput &&
                        active.connection.allows(PacketType.SCREEN_SHARE_INPUT, false)
                }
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

    // Session-local surfaces, including a tight staging buffer for padded ImageReader rows.
    private class PhoneFrameEncoder {
        private var bitmap: Bitmap? = null
        private var tight: java.nio.ByteBuffer? = null
        private val jpeg = java.io.ByteArrayOutputStream(128 * 1024)

        fun encode(image: Image, initialQuality: Int): Boolean {
            val plane = image.planes[0]
            val row = image.width * 4
            if (plane.pixelStride != 4 || plane.rowStride < row) return false
            val target = bitmap?.takeIf { it.width == image.width && it.height == image.height }
                ?: Bitmap.createBitmap(image.width, image.height, Bitmap.Config.ARGB_8888).also {
                    bitmap?.recycle()
                    bitmap = it
                }
            val pixels = plane.buffer
            if (plane.rowStride == row) {
                target.copyPixelsFromBuffer(pixels)
            } else {
                val bytes = row * image.height
                val packed = tight?.takeIf { it.capacity() >= bytes }
                    ?: java.nio.ByteBuffer.allocateDirect(bytes).also { tight = it }
                packed.clear()
                val start = pixels.position()
                // The last row need not include trailing padding.
                repeat(image.height) { y ->
                    val offset = start + y * plane.rowStride
                    pixels.limit(offset + row)
                    pixels.position(offset)
                    packed.put(pixels)
                }
                packed.flip()
                target.copyPixelsFromBuffer(packed)
            }
            var quality = initialQuality
            while (true) {
                jpeg.reset()
                if (!target.compress(Bitmap.CompressFormat.JPEG, quality, jpeg)) return false
                if (jpeg.size() in 1..MAX_FRAME_BYTES) return true
                if (quality == 40) return false
                quality = maxOf(40, quality - 6)
            }
        }

        fun write(output: DataOutputStream): Int {
            val frame = checkNotNull(bitmap)
            output.writeInt(jpeg.size())
            output.writeShort(frame.width)
            output.writeShort(frame.height)
            jpeg.writeTo(output)
            output.flush()
            return jpeg.size()
        }

        fun close() { bitmap?.recycle() }
    }

    private fun readFrame(input: DataInputStream): VideoFrame? {
        val size = try { input.readInt() } catch (_: java.io.EOFException) { return null }
        val width = input.readUnsignedShort()
        val height = input.readUnsignedShort()
        if (size !in 1..MAX_FRAME_BYTES || width !in 1..1280 || height !in 1..1280) {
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
        val audio: ScreenAudioChannel? = null,
        val mediaMute: ShareMute? = null,
        val projection: MediaProjection? = null,
        @Volatile var sourceWidth: Int = 0,
        @Volatile var sourceHeight: Int = 0
    ) {
        @Volatile var phonePointer: String? = null
        var pointerId: String? = null
        var pointerWidth = 0
        var pointerHeight = 0
        var pointerLoop: Job? = null
        var pointerPosition: Pair<Float, Float>? = null
        var audioJob: Job? = null
        var audioSession: String? = null
        @Volatile var routeRequest = 0L
        @Volatile var requestedTarget: PlaybackTarget? = null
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

        @Synchronized fun close() {
            phonePointer?.let(RemoteInputAccessibilityService::release)
            pointerLoop?.cancel()
            mediaMute?.apply(false)
            audioJob?.cancel()
            audio?.close()
            receiveJob?.cancel()
            sendJob?.cancel()
            requestTimeoutJob?.cancel()
            try { listener?.close() } catch (_: Exception) { }
            try { clientSocket?.close() } catch (_: Exception) { }
            try { serverSocket?.close() } catch (_: Exception) { }
            imageChannel?.cancel()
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
