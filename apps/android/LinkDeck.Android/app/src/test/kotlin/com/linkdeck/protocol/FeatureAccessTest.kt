package com.linkdeck.protocol

import kotlinx.coroutines.test.TestScope
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class FeatureAccessTest {
    @get:Rule val folder = TemporaryFolder()
    private val scope = TestScope()
    private fun load() = PairingManager(folder.root, scope)
    private fun legacy(): PairingManager {
        folder.newFile("paired_devices.json").writeText("""[
          {"deviceId":"a","deviceName":"A","certFingerprint":"AA","enabledPlugins":["clipboard"]},
          {"deviceId":"b","deviceName":"B","certFingerprint":"BB","enabledPlugins":[]}
        ]""")
        return load()
    }

    @Test fun migrationPreservesLegacyWithoutExpandingRestrictedLists() {
        val devices = legacy()
        val a = devices.getPairedDevice("a")!!
        assertEquals(setOf("clipboard"), a.enabledPlugins)
        assertEquals(a.enabledPlugins, a.sendPlugins)
        val b = devices.getPairedDevice("b")!!
        assertEquals(17, b.enabledPlugins.size)
        assertEquals(b.enabledPlugins, b.sendPlugins)
    }

    @Test fun finalToggleStaysOffAcrossRestartsAndIsIndependentPerDirection() {
        val devices = legacy()
        assertTrue(devices.setPluginEnabled("a", "clipboard", false, sending = false))
        val a = load().getPairedDevice("a")!!
        assertFalse(FeatureAccess.allows(a, "linkdeck.clipboard.sync", false))
        assertTrue(FeatureAccess.allows(a, "linkdeck.clipboard.sync", true))
        assertTrue(devices.setPluginEnabled("a", "clipboard", false, sending = true))
        val restarted = load()
        assertTrue(restarted.getPairedDevice("a")!!.sendPlugins.isEmpty())
        assertTrue(restarted.getPairedDevice("a")!!.enabledPlugins.isEmpty())
        assertEquals(17, restarted.getPairedDevice("b")!!.sendPlugins.size)
        assertFalse(restarted.setPluginEnabled("unknown", "media", true, true))
    }

    @Test fun ownerMustBeSameConnectionAndPin() {
        val device = legacy().getPairedDevice("a")
        val original = Any()
        assertTrue(FeatureAccess.owns(original, original, device, "aa"))
        assertFalse(FeatureAccess.owns(original, Any(), device, "aa"))
        assertFalse(FeatureAccess.owns(original, original, device, "bb"))
        assertFalse(FeatureAccess.owns(original, original, null, "aa"))
    }

    @Test fun screenInputNeedsBothPermissionsAndUnknownTrafficFailsClosed() {
        val device = PairedDevice("a", "A", "aa", enabledPlugins = setOf("screen"), sendPlugins = setOf("screen", "input"))
        assertTrue(FeatureAccess.allows(device, PacketType.SCREEN_SHARE_STOP, false))
        assertFalse(FeatureAccess.allows(device, PacketType.SCREEN_SHARE_INPUT, false))
        assertTrue(FeatureAccess.allows(device, PacketType.SCREEN_SHARE_INPUT, true))
        assertFalse(FeatureAccess.allows(null, PacketType.SCREEN_SHARE_INPUT, true))
        assertFalse(FeatureAccess.allows(device, "linkdeck.screenX.input", true))
        assertFalse(FeatureAccess.transport("linkdeck.pair.other"))
        assertTrue(FeatureAccess.transport(PacketType.HEARTBEAT_PING))
    }

    @Test fun twoRecipientsRecheckRevocationAndReplacementBeforeDelivery() {
        val devices = legacy()
        val sessions = mutableMapOf("a" to Any(), "b" to Any())
        val queued = sessions.toMap()
        fun recipients(type: String) = queued.filter { (id, source) ->
            val record = devices.getPairedDevice(id)
            FeatureAccess.owns(source, sessions[id], record, id.repeat(2)) &&
                FeatureAccess.allows(record, type, sending = true)
        }.keys

        assertEquals(setOf("a", "b"), recipients(PacketType.CLIPBOARD_CONTENT))
        assertTrue(devices.setPluginEnabled("a", "clipboard", false, sending = true))
        assertEquals(setOf("b"), recipients(PacketType.CLIPBOARD_CONTENT))
        assertEquals(setOf("b"), recipients(PacketType.SCREEN_SHARE_INPUT))
        sessions["b"] = Any()
        assertTrue(recipients(PacketType.SCREEN_SHARE_INPUT).isEmpty())
        assertTrue(recipients(PacketType.CLIPBOARD_CONTENT).isEmpty())
    }

    @Test fun everyKnownPluginHonorsDirectionAndRevocation() {
        val granted = legacy().getPairedDevice("b")!!
        for (name in FeatureAccess.legacyDefaults) {
            val type = "linkdeck.$name.test"
            val device = granted.copy(sendPlugins = granted.sendPlugins - name)
            assertTrue(name, FeatureAccess.allows(device, type, false))
            assertFalse(name, FeatureAccess.allows(device, type, true))
            assertFalse(name, FeatureAccess.allows(granted.copy(enabledPlugins = emptySet()), type, false))
        }
    }

    @Test fun staleForgetAndFailedSaveDoNotChangeStoredPermissions() {
        val devices = legacy()
        assertFalse(devices.unpairDevice("a", "bb"))
        folder.newFolder("paired_devices.json.tmp")
        assertFalse(devices.setPluginEnabled("a", "media", true, sending = true))
        assertFalse(devices.unpairDevice("a", "aa"))
        assertEquals(setOf("clipboard"), devices.getPairedDevice("a")!!.sendPlugins)
        assertEquals(setOf("clipboard"), load().getPairedDevice("a")!!.sendPlugins)
    }
}
