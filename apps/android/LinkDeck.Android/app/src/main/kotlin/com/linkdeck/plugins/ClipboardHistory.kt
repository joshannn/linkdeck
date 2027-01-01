package com.linkdeck.plugins

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow

internal data class AndroidClipboardItem(val text: String, val timestamp: Long, val isFromPc: Boolean,
    val receiptId: String? = null, val session: Any? = null, val delivered: Boolean = false)

internal class ClipboardHistory(private val elapsed: () -> Long) {
    private data class Key(val id: String, val fingerprint: String)
    private data class Entry(val item: AndroidClipboardItem, val added: Long)
    private val entries = mutableMapOf<Key, List<Entry>>()
    private val changes = MutableStateFlow(0L)
    val revision = changes.asStateFlow()

    @Synchronized fun record(id: String, fingerprint: String, item: AndroidClipboardItem, current: () -> Boolean) {
        if (!current() || item.text.isEmpty() || fingerprint.isBlank() || id.isBlank()) return
        val key = Key(id, fingerprint.lowercase())
        val now = elapsed()
        entries[key] = listOf(Entry(item, now)) + entries[key].orEmpty().filter { now - it.added < TTL }.take(29)
        changes.value++
    }

    @Synchronized fun confirm(id: String, fingerprint: String, session: Any, receipt: String) {
        val key = Key(id, fingerprint.lowercase())
        val list = entries[key] ?: return
        val match = list.find { !it.item.isFromPc && !it.item.delivered &&
            it.item.session === session && it.item.receiptId == receipt && elapsed() - it.added < TTL } ?: return
        entries[key] = list.map { if (it === match) it.copy(item = it.item.copy(delivered = true)) else it }
        changes.value++
    }

    @Synchronized fun read(id: String, fingerprint: String): List<AndroidClipboardItem> {
        val now = elapsed()
        return entries[Key(id, fingerprint.lowercase())].orEmpty().filter { now - it.added < TTL }.map { it.item }
    }

    @Synchronized fun clear(id: String, fingerprint: String) {
        if (entries.remove(Key(id, fingerprint.lowercase())) != null) changes.value++
    }

    @Synchronized fun expire() {
        val now = elapsed()
        for ((key, items) in entries.toMap()) {
            val live = items.filter { now - it.added < TTL }
            if (live.size == items.size) continue
            if (live.isEmpty()) entries.remove(key) else entries[key] = live
            changes.value++
        }
    }

    @Synchronized fun clearAll() {
        entries.clear()
        changes.value++
    }

    companion object { const val TTL = 60 * 60 * 1000L }
}
