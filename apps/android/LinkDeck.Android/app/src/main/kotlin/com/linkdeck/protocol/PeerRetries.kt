package com.linkdeck.protocol

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

internal class PeerRetries(private val scope: CoroutineScope) {
    private val jobs = mutableMapOf<String, Job>()

    @Synchronized fun pending(id: String) = jobs[id]?.isActive == true

    @Synchronized fun schedule(id: String, eligible: () -> Boolean, attempt: suspend () -> Unit) {
        if (!eligible() || pending(id)) return
        val job = scope.launch(start = CoroutineStart.LAZY) {
            var wait = 0L
            while (isActive && eligible()) {
                wait = nextDelay(wait)
                delay(wait)
                if (!isActive || !eligible()) break
                attempt()
            }
        }
        jobs[id] = job
        job.invokeOnCompletion { synchronized(this) { if (jobs[id] === job) jobs.remove(id) } }
        job.start()
    }

    @Synchronized fun reset(id: String) { jobs.remove(id)?.cancel() }
    @Synchronized fun stop() {
        val old = jobs.values.toList()
        jobs.clear()
        old.forEach { it.cancel() }
    }

    companion object {
        fun nextDelay(current: Long): Long = if (current <= 0) Packet.RECONNECT_INITIAL_MS else
            (current * Packet.RECONNECT_MULTIPLIER).toLong().coerceAtMost(Packet.RECONNECT_MAX_MS)
    }
}
