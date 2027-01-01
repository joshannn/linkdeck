package com.linkdeck.protocol

import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.advanceUntilIdle
import kotlinx.coroutines.test.currentTime
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class PeerRetriesTest {
    @Test fun repeatedFailuresBackOffAndDuplicateSchedulesDoNotStack() = runTest {
        val retries = PeerRetries(this)
        val calls = mutableListOf<Long>()
        repeat(5) { retries.schedule("a", { calls.size < 4 }) { calls += currentTime } }
        advanceUntilIdle()
        assertEquals(listOf(1000L, 3000L, 7000L, 15000L), calls)
        assertFalse(retries.pending("a"))
    }

    @Test fun revokedPeerAndCancelledPeerDoNotRetry() = runTest {
        val retries = PeerRetries(this)
        var eligible = true
        retries.schedule("a", { true }) { fail("cancelled") }
        retries.schedule("b", { eligible }) { fail("revoked") }
        retries.reset("a")
        assertTrue(retries.pending("b"))
        eligible = false
        advanceUntilIdle()
        assertFalse(retries.pending("b"))
        retries.schedule("c", { true }) { fail("stopped") }
        retries.stop()
        advanceUntilIdle()
        assertFalse(retries.pending("c"))
    }
}
