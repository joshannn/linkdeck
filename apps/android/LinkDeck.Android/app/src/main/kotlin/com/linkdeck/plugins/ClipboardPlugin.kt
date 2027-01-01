package com.linkdeck.plugins

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.os.Handler
import android.os.Looper
import com.linkdeck.protocol.ConnectionManager
import com.linkdeck.protocol.DeviceConnection
import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import com.linkdeck.util.AppPreferences
import com.linkdeck.util.Logger
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.jsonPrimitive
import java.util.concurrent.ConcurrentLinkedQueue

data class AndroidClipboardItem(val text: String, val timestamp: Long, val isFromPc: Boolean)

/**
 * Handles Android clipboard synchronization:
 * - On Android 10+, background clipboard reading is restricted; sending is triggered via:
 *   Quick Settings tile, persistent notification action, share sheet, or in-app button.
 * - Optional automatic foreground sync via OnPrimaryClipChangedListener when enabled.
 * - Writing PC clipboard content to the Android clipboard works reliably.
 * - In-memory history buffer of the last 30 items.
 */
class ClipboardPlugin(
    private val context: Context,
    private val preferences: AppPreferences,
    private val connectionManager: ConnectionManager
) : Plugin {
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
        enqueue = { peer, packet -> peer.send(packet) },
        now = { android.os.SystemClock.elapsedRealtime() }
    )

    private val historyQueue = ConcurrentLinkedQueue<AndroidClipboardItem>()
    private val _historyFlow = MutableStateFlow<List<AndroidClipboardItem>>(emptyList())
    val historyFlow: StateFlow<List<AndroidClipboardItem>> = _historyFlow.asStateFlow()

    private var lastReceivedText: String? = null

    private val clipChangedListener = ClipboardManager.OnPrimaryClipChangedListener {
        handleLocalClipboardChanged()
    }

    override suspend fun initialize() {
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

    private fun readText(): ClipboardText? {
        return try {
            val clip = clipboardManager.primaryClip ?: return null
            if (clip.itemCount == 0) return null
            val description = clip.description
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
        val clip = readText() ?: return
        if (clip.sensitive || clip.text.isEmpty() || clip.text == lastReceivedText) return
        lastReceivedText = null
        var queued = false
        for ((id, peer) in peers) {
            if (sender.send(id, peer, ClipboardSource.AUTO) { clip } == ClipboardResult.QUEUED) queued = true
        }
        if (queued) recordHistory(clip.text, isFromPc = false)
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        when (packet.type) {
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
        if (!isImage) {
            val text = body["text"]?.jsonPrimitive?.content ?: return
            if (text.isNotEmpty()) {
                // Copy to Android clipboard on UI thread
                mainHandler.post {
                    try {
                        if (!connection.allows(PacketType.CLIPBOARD_CONTENT, false)) return@post
                        val clip = ClipData.newPlainText("LinkDeck", text)
                        lastReceivedText = text
                        clipboardManager.setPrimaryClip(clip)
                        recordHistory(text, isFromPc = true)
                        Logger.i("ClipboardPlugin", "Copied PC clipboard to phone (${text.length} chars)")
                    } catch (e: Exception) {
                        Logger.w("ClipboardPlugin", "Failed to set phone clipboard: ${e.message}")
                    }
                }
            }
        }
    }

    internal fun sendTo(id: String, selected: DeviceConnection?, text: String? = null): ClipboardResult {
        var content: ClipboardText? = null
        val source = if (text == null) ClipboardSource.CURRENT else ClipboardSource.PROVIDED
        val result = sender.send(id, selected, source) {
            val clip = if (text == null) readText() else ClipboardText(text, 0L)
            content = clip
            clip
        }
        if (result == ClipboardResult.QUEUED) content?.let { recordHistory(it.text, isFromPc = false) }
        return result
    }

    internal fun requestPcClipboard(peer: DeviceConnection?): Boolean =
        peer != null && peer.allows(PacketType.CLIPBOARD_CONTENT, false) &&
            peer.send(Packet(type = PacketType.CLIPBOARD_REQUEST))

    private fun recordHistory(text: String, isFromPc: Boolean) {
        val item = AndroidClipboardItem(text, System.currentTimeMillis(), isFromPc)
        historyQueue.offer(item)
        while (historyQueue.size > 30) {
            historyQueue.poll()
        }
        _historyFlow.value = historyQueue.toList().reversed()
    }

    override suspend fun shutdown() {
        mainHandler.post {
            try {
                clipboardManager.removePrimaryClipChangedListener(clipChangedListener)
            } catch (_: Exception) {
            }
        }
        historyQueue.clear()
        _historyFlow.value = emptyList()
    }
}
