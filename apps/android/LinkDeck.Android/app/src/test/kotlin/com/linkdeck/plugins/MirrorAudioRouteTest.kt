package com.linkdeck.plugins

import org.junit.Assert.*
import org.junit.Test

class MirrorAudioRouteTest {
    @Test fun previouslyMutedPhoneStaysMuted() {
        val mute = ShareMute({ true }, { fail("Unexpected media change") })
        assertTrue(mute.apply(true))
        assertTrue(mute.apply(false))
    }

    @Test fun restoresOnlyOurMuteAndRespectsUserOverride() {
        var muted = false
        val changes = mutableListOf<Boolean>()
        val mute = ShareMute({ muted }, { changes.add(it); muted = it })
        mute.apply(true)
        mute.apply(true)
        mute.apply(false)
        mute.apply(true)
        muted = false
        mute.apply(false)
        assertEquals(listOf(true, false, true), changes)
    }

    @Test fun fixedVolumeReportsFailure() {
        assertFalse(ShareMute({ false }, {}).apply(true))
    }

    @Test fun delayIsBoundedForDualPlaybackOnly() {
        assertEquals(500, MirrorAudioRoute(delayMs = 501).appliedDelay)
        assertEquals(0, MirrorAudioRoute(PlaybackTarget.PC, 100).appliedDelay)
        assertEquals(0, MirrorAudioRoute(PlaybackTarget.PHONE, 100).appliedDelay)
    }
}
