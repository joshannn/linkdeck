package com.linkdeck.service

import org.junit.Assert.*
import org.junit.Test

class TouchSequenceTest {
    @Test fun onlyMovementCoalesces() {
        val touch = TouchSequence()
        assertFalse(touch.offer("move", 0f, 0f))
        assertFalse(touch.offer("down", Float.NaN, 0f))
        assertTrue(touch.offer("down", .1f, .1f))
        repeat(100) { touch.offer("move", it / 100f, 0f) }
        touch.offer("up", 1f, 1f)
        assertEquals("down", touch.take()?.phase)
        assertEquals(.99f, touch.take()!!.x, .001f)
        assertEquals("up", touch.take()?.phase)
        assertNull(touch.take())
    }

    @Test fun revocationReleasesAtLastDispatchedPointAndDiscardsQueuedMotion() {
        val touch = TouchSequence()
        touch.offer("down", .2f, .4f)
        touch.take()
        touch.offer("move", .7f, .9f)
        touch.release()
        assertEquals(TouchSequence.Step("up", .2f, .4f), touch.take())
        touch.release()
        assertNull(touch.take())
    }

    @Test fun fastSecondTapKeepsTransitionsOrdered() {
        val touch = TouchSequence()
        repeat(2) { touch.offer("down", .3f, .4f); touch.offer("up", .3f, .4f) }
        assertEquals(listOf("down", "up", "down", "up"), List(4) { touch.take()!!.phase })
    }
}
