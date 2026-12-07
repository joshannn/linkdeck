package com.linkdeck.protocol

import org.junit.Assert.assertEquals
import org.junit.Test

class ReconnectBackoffTest {

    // Helper implementing the backoff formula from ConnectionManager
    private fun getNextDelay(current: Long): Long {
        if (current <= 0) return Packet.RECONNECT_INITIAL_MS
        val next = (current * Packet.RECONNECT_MULTIPLIER).toLong()
        return next.coerceAtMost(Packet.RECONNECT_MAX_MS)
    }

    @Test
    fun testInitialDelay() {
        val delay = getNextDelay(0L)
        assertEquals(1000L, delay)
    }

    @Test
    fun testExponentialProgression() {
        var delay = getNextDelay(0L)
        assertEquals(1000L, delay)

        delay = getNextDelay(delay)
        assertEquals(2000L, delay)

        delay = getNextDelay(delay)
        assertEquals(4000L, delay)

        delay = getNextDelay(delay)
        assertEquals(8000L, delay)

        delay = getNextDelay(delay)
        assertEquals(16000L, delay)

        delay = getNextDelay(delay)
        assertEquals(30000L, delay) // Capped at 30,000ms (32,000 clamped to 30,000)

        // Stays capped
        delay = getNextDelay(delay)
        assertEquals(30000L, delay)
    }

    @Test
    fun testCapAtThirtySeconds() {
        val delay = getNextDelay(20000L)
        assertEquals(30000L, delay)
    }
}
