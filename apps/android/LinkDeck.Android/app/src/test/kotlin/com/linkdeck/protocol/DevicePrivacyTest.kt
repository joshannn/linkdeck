package com.linkdeck.protocol

import kotlinx.coroutines.test.TestScope
import kotlinx.serialization.json.Json
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class DevicePrivacyTest {
    @get:Rule val folder = TemporaryFolder()
    private val scope = TestScope()
    private fun load() = PairingManager(folder.root, scope)
    private fun paired(): PairingManager {
        folder.newFile("paired_devices.json").writeText("""[
          {"deviceId":"a","deviceName":"A","certFingerprint":"aa","lastSeen":123,"enabledPlugins":["media"],"sendPlugins":["file"]},
          {"deviceId":"b","deviceName":"B","certFingerprint":"bb","enabledPlugins":["input"]}
        ]""")
        return load()
    }

    @Test fun pauseSurvivesRestartAndOnlyResumeRestoresAccess() {
        val manager = paired()
        val original = manager.getPairedDevice("a")!!
        assertFalse(original.connectionPaused)
        assertTrue(manager.setPaused(original, true))
        val restarted = load()
        val paused = restarted.getPairedDevice("a")!!
        assertTrue(paused.connectionPaused)
        assertFalse(restarted.getPairedDevice("b")!!.connectionPaused)
        val peer = Any()
        assertFalse(FeatureAccess.owns(peer, peer, paused, "aa"))
        assertFalse(FeatureAccess.allows(paused, PacketType.FILE_SEND, true))
        assertFalse(FeatureAccess.allows(paused, PacketType.MEDIA_STATE, false))
        assertFalse(restarted.setPaused(original, false))
        assertTrue(restarted.setPaused(paused, false))
        assertEquals(original, load().getPairedDevice("a"))
    }

    @Test fun staleIdentityCannotEditPauseOrForget() {
        val manager = paired()
        val device = manager.getPairedDevice("a")!!
        val stale = device.copy(certFingerprint = "other")
        assertFalse(manager.setPaused(stale, true))
        assertFalse(manager.revokeAll(stale))
        assertFalse(manager.setPluginEnabled("a", "file", false, true, stale.certFingerprint))
        assertFalse(manager.unpairDevice("a", stale.certFingerprint))
        assertEquals(device, manager.getPairedDevice("a"))
    }

    @Test fun revokeAllPreservesPairingAndDoesNotAffectOtherDevices() {
        val manager = paired()
        val a = manager.getPairedDevice("a")!!
        assertTrue(manager.revokeAll(a))
        val restored = load()
        val revoked = restored.getPairedDevice("a")!!
        assertTrue(revoked.enabledPlugins.isEmpty() && revoked.sendPlugins.isEmpty())
        assertTrue(restored.unpairDevice("a", "aa"))
        assertNull(load().getPairedDevice("a"))
        assertEquals(setOf("input"), load().getPairedDevice("b")!!.sendPlugins)
    }

    @Test fun failedSaveKeepsActiveStateAndPermissions() {
        val manager = paired()
        val device = manager.getPairedDevice("a")!!
        folder.newFolder("paired_devices.json.tmp")
        assertFalse(manager.setPaused(device, true))
        assertFalse(manager.revokeAll(device))
        assertEquals(device, manager.getPairedDevice("a"))
        assertEquals(device, load().getPairedDevice("a"))
    }

    @Test fun activityIsBoundedGroupedIsolatedAndContentFree() {
        val activity = SessionActivity()
        activity.record("linkdeck.unknown.private", true, true)
        activity.record(PacketType.HEARTBEAT_PING, true, true)
        repeat(2) { activity.record("linkdeck.media.private", false, false) }
        val entry = activity.snapshot().single()
        assertEquals(2, entry.count)
        assertEquals("media", entry.feature)
        assertFalse(entry.allowed || entry.sending)
        assertFalse(entry.toString().contains("private"))
        repeat(30) { activity.record(PacketType.FILE_SEND, it % 2 == 0, true) }
        assertEquals(24, activity.snapshot().size)
        assertTrue(SessionActivity().snapshot().isEmpty())
        activity.clear()
        assertTrue(activity.snapshot().isEmpty())
    }

    @Test fun capabilitiesCannotGrantAccessAndIgnoreUnknownValues() {
        val reported = Json.parseToJsonElement("""["media","media","file","private",{},null]""")
        assertEquals(setOf("media","file"), SessionActivity.capabilities(reported))
        assertNull(SessionActivity.capabilities(null))
        assertFalse(FeatureAccess.allows(paired().getPairedDevice("a"), PacketType.FILE_SEND, false))
    }
}
