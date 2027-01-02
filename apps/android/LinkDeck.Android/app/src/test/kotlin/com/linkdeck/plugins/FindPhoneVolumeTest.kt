package com.linkdeck.plugins

import org.junit.Assert.*
import org.junit.Test

class FindPhoneVolumeTest {
    @Test fun boostsMutedAndQuietAlarmsThenRestoresTheOriginalLevel() {
        for (startingLevel in listOf(0, 1, 4, 14)) {
            var level = startingLevel
            val writes = mutableListOf<Int>()
            val volume = FindPhoneVolume({ level }, { 15 }) { level = it; writes.add(it) }
            volume.raise()
            volume.raise()
            assertEquals(15, level)
            volume.restore()
            volume.restore()
            assertEquals(listOf(15, startingLevel), writes)
            assertEquals(startingLevel, level)
        }
    }

    @Test fun alreadyAtMaximumDoesNotNeedAWrite() {
        val volume = FindPhoneVolume({ 7 }, { 7 }) { fail("Unexpected volume write") }
        volume.raise()
        volume.restore()
    }

    @Test fun respectsManualChangesAndTakesANewSnapshotNextTime() {
        var level = 2
        val volume = FindPhoneVolume({ level }, { 7 }) { level = it }
        volume.raise()
        level = 3
        volume.restore()
        assertEquals(3, level)
        volume.raise()
        assertEquals(7, level)
        volume.restore()
        assertEquals(3, level)
    }

    @Test fun blockedVolumeChangeDoesNotScheduleARestore() {
        var writes = 0
        val volume = FindPhoneVolume({ 0 }, { 7 }) {
            writes++
            throw SecurityException("Fixed volume")
        }
        assertTrue(runCatching { volume.raise() }.isFailure)
        volume.restore()
        assertEquals(1, writes)
    }
}
