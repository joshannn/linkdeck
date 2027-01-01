package com.linkdeck.plugins

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.net.Uri
import androidx.core.content.FileProvider
import com.linkdeck.protocol.FileTransferManager
import java.util.UUID
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.coroutines.CancellationException
import android.os.Handler
import android.os.Looper
import com.linkdeck.protocol.ConnectionManager
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import com.linkdeck.util.AppPreferences
import com.linkdeck.util.Logger
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put

/**
 * Handles Android clipboard synchronization:
 * - On Android 10+, background clipboard reading is restricted; sending is triggered via:
 *   Quick Settings tile, persistent notification action, share sheet, or in-app button.
 * - Optional automatic foreground sync via OnPrimaryClipChangedListener when enabled.
 * - Writing PC clipboard content to the Android clipboard works reliably.
 * - In-memory history buffer of the last 30 text items per paired PC for up to one hour.
 */
class ClipboardPlugin(
    private val context: Context,
    private val preferences: AppPreferences,
    private val connectionManager: ConnectionManager,
    private val transfers: FileTransferManager
) : Plugin {
    private companion object { const val LOCAL_ONLY = "com.linkdeck.clipboard.localOnly" }
    override val name: String = "clipboard"
    override val packetTypePrefix: String = "linkdeck.clipboard."

    private val clipboardManager = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
    private val mainHandler = Handler(Looper.getMainLooper())
    // Installed only by the resumed activity. Check actual window focus again on every read.
    internal var foreground: (() -> Boolean)? = null
    internal var choosingTarget = false
    internal var autoSync = false
    private val sender = ClipboardSender(
        foreground = { foreground?.invoke() == true },
        current = { connectionManager.activeConnections.value[it] },
        permitted = { it.allows(PacketType.CLIPBOARD_CONTENT, true) },
        enqueue = { peer, packet ->
            peer.send(packet).also { queued ->
                if (queued) recordHistory(peer, packet.body.getValue("text").jsonPrimitive.content,
                    isFromPc = false, receipt = packet.clipboardReceipt())
            }
        },
        now = { android.os.SystemClock.elapsedRealtime() }
    )

    internal val history = ClipboardHistory { android.os.SystemClock.elapsedRealtime() }
    @Volatile private var stopped = false
    private val cleanup = object : Runnable {
        override fun run() {
            if (stopped) return
            history.expire()
            mainHandler.postDelayed(this, 30_000)
        }
    }

    private fun localClip(text: String) = ClipData.newPlainText("LinkDeck", text).apply {
        description.extras = android.os.PersistableBundle().apply { putBoolean(LOCAL_ONLY, true) }
    }

    private val clipChangedListener = ClipboardManager.OnPrimaryClipChangedListener {
        handleLocalClipboardChanged()
    }

    override suspend fun initialize() {
        withContext(Dispatchers.IO) {
            // Recover expiry after process death. Only remove our own staged clipboard images.
            java.io.File(context.cacheDir, "transfers").listFiles()?.filter {
                it.name.matches(Regex("[0-9a-f-]{36}-clipboard[.]png")) &&
                    System.currentTimeMillis() - it.lastModified() >= ClipboardHistory.TTL
            }?.forEach { it.delete() }
        }
        connectionManager.onForgotten = history::clear
        mainHandler.post(cleanup)
        preferences.enableAutoClipboardSyncForUpgrade()
        mainHandler.post {
            try {
                clipboardManager.addPrimaryClipChangedListener(clipChangedListener)
            } catch (e: Exception) {
                Logger.w("ClipboardPlugin", "Could not attach clip listener: ${e.message}")
            }
        }
        Logger.d("ClipboardPlugin", "Clipboard plugin initialized")
    }

    private fun readText(automatic: Boolean = false): ClipboardText? {
        return try {
            val clip = clipboardManager.primaryClip ?: return null
            if (clip.itemCount == 0) return null
            val description = clip.description
            if (automatic && description.extras?.getBoolean(LOCAL_ONLY) == true) return null
            if (description.extras?.getBoolean("android.content.extra.IS_SENSITIVE") == true) {
                return ClipboardText("", description.timestamp, sensitive = true)
            }
            // Never dereference content URIs or stringify intents for a text send.
            ClipboardText(clip.getItemAt(0).text?.toString().orEmpty(), description.timestamp)
        } catch (_: Exception) {
            null
        }
    }

    internal fun handleLocalClipboardChanged() {
        if (choosingTarget || !autoSync || foreground?.invoke() != true) return
        val peers = connectionManager.activeConnections.value
        if (peers.values.none { it.allows(PacketType.CLIPBOARD_CONTENT, true) }) return
        val clip = readText(automatic = true) ?: return
        if (clip.sensitive || clip.text.isEmpty()) return
        for ((id, peer) in peers) {
            sender.send(id, peer, ClipboardSource.AUTO) { clip }
        }
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        when (packet.type) {
            PacketType.CLIPBOARD_RECEIVED -> {
                val receipt = packet.clipboardReceipt() ?: return
                mainHandler.post {
                    if (connection.allows(PacketType.CLIPBOARD_RECEIVED, false))
                        history.confirm(connection.remoteDeviceId ?: return@post,
                            connection.remoteFingerprint ?: return@post, connection.sessionToken, receipt)
                }
            }
            PacketType.CLIPBOARD_CONTENT -> {
                receiveContentFromPc(connection, packet)
            }
            PacketType.CLIPBOARD_REQUEST -> {
                mainHandler.post {
                    if (!choosingTarget && connection.allows(PacketType.CLIPBOARD_REQUEST, false)) {
                        sendTo(connection.remoteDeviceId ?: return@post, connection)
                    }
                }
            }
        }
    }

    private fun receiveContentFromPc(connection: DeviceConnection, packet: Packet) {
        val body = packet.body
        val isImage = body["isImage"]?.jsonPrimitive?.booleanOrNull ?: false
        if (isImage) {
            receiveImage(connection, packet)
        } else {
            val text = body["text"]?.jsonPrimitive?.content ?: return
            if (text.isNotEmpty()) {
                // Copy to Android clipboard on UI thread
                mainHandler.post {
                    try {
                        if (!connection.allows(PacketType.CLIPBOARD_CONTENT, false)) return@post
                        clipboardManager.setPrimaryClip(localClip(text))
                        recordHistory(connection, text, isFromPc = true)
                        packet.clipboardReceipt()?.let { receipt ->
                            connection.send(Packet(type = PacketType.CLIPBOARD_RECEIVED, body = buildJsonObject {
                                put("receiptId", receipt)
                            }))
                        }
                        Logger.i("ClipboardPlugin", "Copied PC clipboard to phone (${text.length} chars)")
                    } catch (e: Exception) {
                        Logger.w("ClipboardPlugin", "Failed to set phone clipboard: ${e.message}")
                    }
                }
            }
        }
    }

    private fun receiveImage(peer: DeviceConnection, packet: Packet) {
        if (packet.payloadSize !in 33L..ClipboardImage.MAX_BYTES.toLong()) return
        val host = peer.socket.inetAddress.hostAddress ?: return
        transfers.receivePayload(UUID.randomUUID().toString(), host, packet.payloadPort, "clipboard.png",
            packet.payloadSize, packet.payloadChecksum, peer, PacketType.CLIPBOARD_CONTENT, {}) { file ->
            if (file == null) return@receivePayload
            try {
                file.inputStream().use { ClipboardImage.read(it) }
                val uri = FileProvider.getUriForFile(context, "${context.packageName}.fileprovider", file)
                mainHandler.post {
                    try {
                        if (stopped || !peer.allows(PacketType.CLIPBOARD_CONTENT, false)) {
                            file.delete()
                            return@post
                        }
                        clipboardManager.setPrimaryClip(ClipData.newUri(context.contentResolver, "LinkDeck", uri))
                        mainHandler.postDelayed({ file.delete() }, ClipboardHistory.TTL)
                    } catch (_: Exception) { file.delete() }
                }
            } catch (_: Exception) { file.delete() }
        }
    }

    internal suspend fun sendImage(peer: DeviceConnection, uri: Uri): String = withContext(Dispatchers.IO) {
        try {
            if (uri.scheme != "content" || !peer.allows(PacketType.CLIPBOARD_CONTENT, true))
                return@withContext "Phone or PC unavailable"
            val bytes = checkNotNull(context.contentResolver.openInputStream(uri)).use { ClipboardImage.read(it) }
            val digest = java.security.MessageDigest.getInstance("SHA-256").digest(bytes)
                .joinToString("") { "%02x".format(it) }
            val id = UUID.randomUUID().toString()
            val (port, checksum) = transfers.startSendSession(id, bytes.inputStream(), bytes.size.toLong(),
                "clipboard.png", peer, PacketType.CLIPBOARD_CONTENT, digest) {}
            val queued = peer.send(Packet(type = PacketType.CLIPBOARD_CONTENT, body = buildJsonObject {
                put("isImage", true)
                put("transferId", id)
            }, payloadPort = port, payloadSize = bytes.size.toLong(), payloadChecksum = checksum))
            if (!queued) transfers.cancelTransfer(id)
            if (queued) "Image queued for PC" else "Connection changed. Try again."
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (_: IllegalArgumentException) {
            "Choose a PNG up to 1 MB and 4096 pixels per side."
        } catch (_: Exception) {
            "Could not send image"
        }
    }

    internal fun sendTo(id: String, selected: DeviceConnection?, text: String? = null): ClipboardResult {
        val source = if (text == null) ClipboardSource.CURRENT else ClipboardSource.PROVIDED
        return sender.send(id, selected, source) {
            if (text == null) readText() else ClipboardText(text, 0L)
        }
    }

    internal fun requestPcClipboard(peer: DeviceConnection?): Boolean =
        peer != null && peer.allows(PacketType.CLIPBOARD_CONTENT, false) &&
            peer.send(Packet(type = PacketType.CLIPBOARD_REQUEST))

    internal fun copyLocally(item: AndroidClipboardItem): Boolean = try {
        // Local history actions must not auto-broadcast to the other PCs.
        clipboardManager.setPrimaryClip(localClip(item.text))
        true
    } catch (_: Exception) { false }

    private fun recordHistory(peer: DeviceConnection, text: String, isFromPc: Boolean, receipt: String? = null) {
        val id = peer.remoteDeviceId ?: return
        val fingerprint = peer.remoteFingerprint ?: return
        history.record(id, fingerprint, AndroidClipboardItem(text, System.currentTimeMillis(), isFromPc, receipt, peer.sessionToken)) {
            !stopped && peer.allows(PacketType.CLIPBOARD_CONTENT, sending = !isFromPc)
        }
    }

    override suspend fun shutdown() {
        stopped = true
        connectionManager.onForgotten = null
        mainHandler.removeCallbacks(cleanup)
        mainHandler.post {
            try {
                clipboardManager.removePrimaryClipChangedListener(clipChangedListener)
            } catch (_: Exception) {
            }
        }
        history.clearAll()
    }
}
