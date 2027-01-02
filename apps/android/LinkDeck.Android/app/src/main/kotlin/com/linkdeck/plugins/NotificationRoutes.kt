package com.linkdeck.plugins

import java.util.UUID

/** A system notification key stays on this phone. Only a session that received
 * the alert may address it. New sessions never inherit old reply buttons. */
internal class NotificationRoutes<T : Any>(private val capacity: Int = 128) {
    private data class Route<T>(val peer: T, val key: String, val id: String, val reply: Boolean)
    private val routes = mutableListOf<Route<T>>()

    @Synchronized
    fun post(peer: T, key: String, reply: Boolean, dismiss: (T, String) -> Unit, enqueue: (String) -> Boolean) {
        val existing = routes.firstOrNull { it.peer === peer && it.key == key }
        val id = existing?.id ?: "phone-${UUID.randomUUID()}"
        if (existing != null) routes.remove(existing)
        if (!enqueue(id)) {
            if (existing != null) dismiss(peer, id)
            return
        }
        if (routes.size >= capacity) routes.removeAt(0).let { dismiss(it.peer, it.id) }
        routes.add(Route(peer, key, id, reply))
    }

    @Synchronized
    fun resolve(peer: T, id: String, reply: Boolean): String? =
        routes.firstOrNull { it.peer === peer && it.id == id && (!reply || it.reply) }?.key

    @Synchronized
    fun remove(key: String, dismiss: (T, String) -> Unit) {
        routes.filter { it.key == key }.forEach { dismiss(it.peer, it.id) }
        routes.removeAll { it.key == key }
    }

    @Synchronized
    fun prune(keep: (T) -> Boolean) {
        routes.removeAll { !keep(it.peer) }
    }
}

// Use a dedicated Android notification tag, never a hash that could cancel an unrelated alert.
internal fun windowsAlertTag(device: String?, pin: String?, id: String): String? {
    if (device.isNullOrBlank() || pin.isNullOrBlank()) return null
    val number = id.removePrefix("windows:").toUIntOrNull() ?: return null
    return "windows:${device.length}:$device:$pin:$number"
}
