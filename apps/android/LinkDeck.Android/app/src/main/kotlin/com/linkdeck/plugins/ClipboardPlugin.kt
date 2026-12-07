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
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put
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
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    private val historyQueue = ConcurrentLinkedQueue<AndroidClipboardItem>()
    private val _historyFlow = MutableStateFlow<List<AndroidClipboardItem>>(emptyList())
    val historyFlow: StateFlow<List<AndroidClipboardItem>> = _historyFlow.asStateFlow()

    @Volatile private var lastReceivedText: String? = null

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

    /** Read immediately from the clipboard callback while Android still permits foreground access. */
    private fun handleLocalClipboardChanged() {
        try {
            val clip = clipboardManager.primaryClip
            val text = if (clip != null && clip.itemCount > 0) {
                clip.getItemAt(0).coerceToText(context)?.toString().orEmpty()
            } else ""
            if (text.isEmpty()) return

            // A PC-originated write fires the same listener. Consume the echo marker once so
            // a later user copy of the same text can still sync back to the PC.
            if (text == lastReceivedText) {
                lastReceivedText = null
                return
            }
            lastReceivedText = null

            scope.launch {
                val autoEnabled = try { preferences.autoClipboardFlow.first() } catch (_: Exception) { false }
                if (autoEnabled) sendTextToPc(null, text)
            }
        } catch (e: Exception) {
            Logger.w("ClipboardPlugin", "Could not read changed clipboard (Android may restrict background access): ${e.message}")
        }
    }

    override suspend fun handlePacket(connection: DeviceConnection, packet: Packet) {
        when (packet.type) {
            PacketType.CLIPBOARD_CONTENT -> {
                receiveContentFromPc(packet)
            }
            PacketType.CLIPBOARD_REQUEST -> {
                sendCurrentClipboard(connection.remoteDeviceId ?: "")
            }
        }
    }

    private fun receiveContentFromPc(packet: Packet) {
        val body = packet.body
        val isImage = body["isImage"]?.jsonPrimitive?.booleanOrNull ?: false
        if (!isImage) {
            val text = body["text"]?.jsonPrimitive?.content ?: return
            if (text.isNotEmpty()) {
                lastReceivedText = text
                recordHistory(text, isFromPc = true)

                // Copy to Android clipboard on UI thread
                mainHandler.post {
                    try {
                        val clip = ClipData.newPlainText("LinkDeck", text)
                        clipboardManager.setPrimaryClip(clip)
                        Logger.i("ClipboardPlugin", "Copied PC clipboard to phone (${text.length} chars)")
                    } catch (e: Exception) {
                        Logger.w("ClipboardPlugin", "Failed to set phone clipboard: ${e.message}")
                    }
                }
            }
        }
    }

    fun sendCurrentClipboard(targetDeviceId: String? = null, ignoreDuplicateToReceived: Boolean = false) {
        mainHandler.post {
            try {
                val clip = clipboardManager.primaryClip
                if (clip != null && clip.itemCount > 0) {
                    val text = clip.getItemAt(0).coerceToText(context)?.toString() ?: ""
                    if (text.isNotEmpty()) {
                        if (ignoreDuplicateToReceived && text == lastReceivedText) {
                            lastReceivedText = null
                        } else {
                            lastReceivedText = null
                            sendTextToPc(targetDeviceId, text)
                        }
                    }
                }
            } catch (e: Exception) {
                Logger.w("ClipboardPlugin", "Could not read clipboard (background restriction): ${e.message}")
            }
        }
    }

    fun sendTextToPc(targetDeviceId: String? = null, text: String) {
        if (text.isEmpty()) return
        recordHistory(text, isFromPc = false)

        val body = buildJsonObject {
            put("text", text)
            put("isImage", false)
        }

        if (!targetDeviceId.isNullOrEmpty()) {
            connectionManager.send(targetDeviceId, Packet(type = PacketType.CLIPBOARD_CONTENT, body = body))
        } else {
            connectionManager.broadcast(Packet(type = PacketType.CLIPBOARD_CONTENT, body = body))
        }
        Logger.i("ClipboardPlugin", "Sent clipboard text to PC (${text.length} chars)")
    }

    fun requestPcClipboard(deviceId: String) {
        connectionManager.send(deviceId, Packet(type = PacketType.CLIPBOARD_REQUEST))
    }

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
