package com.linkdeck.plugins

import com.linkdeck.protocol.Packet
import com.linkdeck.protocol.PacketType
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.JsonPrimitive
import java.util.WeakHashMap

internal fun Packet.clipboardReceipt(): String? =
    (body["receiptId"] as? JsonPrimitive)?.takeIf { it.isString }?.content
        ?.takeIf { it.length == 32 && it.all { c -> c in '0'..'9' || c in 'a'..'f' } }

internal enum class ClipboardResult(val message: String) {
    QUEUED("Queued for this PC. Delivery is unconfirmed."),
    INACTIVE("Unlock your phone and return to LinkDeck to retry."),
    OFFLINE("Connection changed or offline. Select the PC again."),
    DENIED("Clipboard sending is unavailable for this PC."),
    EMPTY("No readable text on the clipboard."),
    SENSITIVE("Sensitive clipboard items stay on this phone."),
    TOO_LARGE("Text exceeds the clipboard packet limit."),
    DUPLICATE("Already queued for this PC."),
    FAILED("Could not queue text. Try again.")
}

internal data class ClipboardText(val text: String, val timestamp: Long, val sensitive: Boolean = false)
internal enum class ClipboardSource { CURRENT, PROVIDED, AUTO }

/** Main-thread only. Bind a click to the exact session displayed, even across a clipboard read. */
internal class ClipboardSender<T : Any>(
    private val foreground: () -> Boolean,
    private val current: (String) -> T?,
    private val permitted: (T) -> Boolean,
    private val enqueue: (T, Packet) -> Boolean,
    private val now: () -> Long
) {
    private data class Sent(val clip: ClipboardText, val time: Long)
    private val last = WeakHashMap<T, Sent>()
    private var targeted: ClipboardText? = null

    fun send(
        id: String,
        selected: T?,
        source: ClipboardSource = ClipboardSource.CURRENT,
        read: () -> ClipboardText?
    ): ClipboardResult {
        if (selected == null || id.isBlank()) return ClipboardResult.OFFLINE
        fun blocked() = when {
            !foreground() -> ClipboardResult.INACTIVE
            current(id) !== selected -> ClipboardResult.OFFLINE
            !permitted(selected) -> ClipboardResult.DENIED
            else -> null
        }
        blocked()?.let { return it }
        val clip = read() ?: return ClipboardResult.EMPTY
        if (clip.sensitive) return ClipboardResult.SENSITIVE
        if (clip.text.isEmpty()) return ClipboardResult.EMPTY
        if (clip.text.length > Packet.MAX_PACKET_SIZE) return ClipboardResult.TOO_LARGE
        // A later resume or listener callback must not broadcast a targeted item,
        // even if its original send failed. A new copy has a new Android timestamp.
        if (source == ClipboardSource.CURRENT) targeted = clip
        if (source == ClipboardSource.AUTO && clip == targeted) return ClipboardResult.DUPLICATE
        val previous = last[selected]
        if (previous?.clip == clip && (source == ClipboardSource.AUTO || now() - previous.time < 1000L)) {
            return ClipboardResult.DUPLICATE
        }
        val packet = Packet(type = PacketType.CLIPBOARD_CONTENT, body = buildJsonObject {
            put("text", clip.text)
            put("isImage", false)
            put("receiptId", java.util.UUID.randomUUID().toString().replace("-", ""))
        })
        if (packet.toJson().encodeToByteArray().size > Packet.MAX_PACKET_SIZE) return ClipboardResult.TOO_LARGE
        blocked()?.let { return it }
        if (!enqueue(selected, packet)) return ClipboardResult.FAILED
        last[selected] = Sent(clip, now())
        return ClipboardResult.QUEUED
    }
}
