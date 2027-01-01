package com.linkdeck.plugins

import org.junit.Assert.*
import org.junit.Test

class RingSessionTest {
    @Test fun onlyAuthorizedOwnerCanRingBeforeDeadline() {
        val peer = Any()
        val alarm = RingSession(peer, 500)
        assertTrue(alarm.active(peer, 30499, true))
        assertFalse(alarm.active(peer, 30500, true))
        assertFalse(alarm.active(peer, 501, false))
        assertFalse(alarm.active(Any(), 501, true))
    }
}
