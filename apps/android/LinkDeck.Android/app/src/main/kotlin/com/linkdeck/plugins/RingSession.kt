package com.linkdeck.plugins

internal class RingSession<T : Any>(val owner: T, private val started: Long) {
    fun active(requester: T, now: Long, allowed: Boolean) =
        requester === owner && allowed && now - started in 0L until 30_000L
}
