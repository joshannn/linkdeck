package com.linkdeck.protocol

import org.junit.Assert.*
import org.junit.Test

class ConnectionPriorityTest {
    @Test fun sameWinnerAsWindowsInEitherArrivalOrder() {
        val pc = ConnectionPriority(false, 99999, 5000)
        val phone = ConnectionPriority(true, 1, 4000)
        val newer = ConnectionPriority(true, 2, 3000)
        val tie = ConnectionPriority(true, 2, 3001)
        for ((winner, loser) in listOf(phone to pc, newer to phone, tie to newer)) {
            assertTrue(winner.winsOver(loser))
            assertFalse(loser.winsOver(winner))
            assertFalse(winner.winsOver(winner))
        }
    }
}
