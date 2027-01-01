package com.linkdeck.protocol

import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.TestScope
import org.junit.Assert.*
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

@OptIn(ExperimentalCoroutinesApi::class)
class PairingAuthorizationTest {
    @get:Rule val folder = TemporaryFolder()
    private val dispatcher = StandardTestDispatcher()
    private val scope = TestScope(dispatcher)
    private var elapsed = 0L
    private var activations = 0
    private lateinit var manager: PairingManager
    private val peer = Peer()

    private class Peer : PairingPeer {
        override var remoteDeviceId: String? = "pc"
        override val remoteDeviceName = "Desktop"
        override var remoteFingerprint: String? = "AB"
        override var availableForPairing = true
        var canWrite = true
        var duringWrite: () -> Unit = {}
        val sent = mutableListOf<String>()

        override fun writePairing(packet: Packet): Boolean {
            duringWrite()
            if (!canWrite) return false
            sent += packet.type
            return true
        }

        override fun close(reason: String?) { availableForPairing = false }
    }

    private fun load() = PairingManager(folder.root, scope, dispatcher) { elapsed }
    @Before fun setup() { manager = load() }

    private fun begin(target: Peer = peer, intent: PairingManager.OutgoingIntent? = null) =
        manager.begin(target, "CD", setOf("media"), intent) { activations++ }

    private fun outgoing() {
        assertTrue(begin(intent = requireNotNull(manager.reserveOutgoing("pc"))))
        assertEquals(listOf(PacketType.PAIR_REQUEST), peer.sent)
    }

    private fun assertUntrusted() {
        assertEquals(0, activations)
        assertTrue(manager.pairedDevices.value.isEmpty())
        assertTrue(load().pairedDevices.value.isEmpty())
        assertFalse(folder.root.resolve("paired_devices.json").exists())
    }

    @Test fun outgoingRequiresOneLiveMatchingResponse() {
        assertFalse(manager.remoteAccepted(peer))
        outgoing()
        val other = Peer()
        assertFalse(manager.remoteAccepted(other))
        manager.disconnected(other)
        assertFalse(begin(other))
        assertUntrusted()
        assertTrue(manager.remoteAccepted(peer))
        assertFalse(manager.remoteAccepted(peer))
        assertEquals(1, activations)
        assertEquals("ab", load().getPairedDevice("pc")?.certFingerprint)
        assertFalse(begin(Peer()))
    }

    @Test fun incomingRequiresCurrentLocalApproval() {
        assertTrue(begin())
        val request = manager.pairingState.value as PairingState.IncomingRequest
        assertFalse(manager.remoteAccepted(peer))
        assertFalse(manager.approve(PairingState.IncomingRequest("pc", "Desktop", request.code)))
        assertUntrusted()
        assertTrue(manager.approve(request))
        assertFalse(manager.approve(request))
        assertEquals(listOf(PacketType.PAIR_ACCEPT), peer.sent)
        assertTrue(load().isDevicePaired("pc"))
        assertEquals(1, activations)
    }

    @Test fun canceledScreenCannotApproveOrCancelRetryWithSameCode() {
        assertTrue(begin())
        val stale = manager.pairingState.value as PairingState.IncomingRequest
        manager.cancel(stale)
        dispatcher.scheduler.runCurrent()
        assertEquals(listOf(PacketType.PAIR_REJECT), peer.sent)
        val retry = Peer()
        assertTrue(begin(retry))
        manager.cancel(stale)
        assertFalse(manager.approve(stale))
        assertUntrusted()
        assertTrue(manager.approve(manager.pairingState.value as PairingState.IncomingRequest))
        assertEquals(listOf(PacketType.PAIR_ACCEPT), retry.sent)
    }

    @Test fun disconnectAndStopInvalidatePendingRequests() {
        outgoing()
        manager.disconnected(peer)
        assertFalse(manager.remoteAccepted(peer))
        val other = Peer()
        assertTrue(begin(other, requireNotNull(manager.reserveOutgoing("pc"))))
        manager.stopPairing()
        assertFalse(manager.remoteAccepted(other))
        assertUntrusted()
    }

    @Test fun canceledOutgoingIgnoresLateResponse() {
        outgoing()
        manager.cancel(manager.pairingState.value as PairingState.OutgoingRequest)
        assertFalse(manager.remoteAccepted(peer))
        assertUntrusted()
    }

    @Test fun failedOrReplacedConnectCannotAuthorizeAnotherSocket() {
        val first = requireNotNull(manager.reserveOutgoing("pc"))
        val second = requireNotNull(manager.reserveOutgoing("pc"))
        assertFalse(begin(intent = first))
        manager.abandon(second)
        assertFalse(begin(intent = second))
        assertFalse(begin(intent = requireNotNull(manager.reserveOutgoing("another-id"))))
        val expired = requireNotNull(manager.reserveOutgoing(null))
        elapsed = Packet.PAIRING_TIMEOUT_MS
        assertFalse(begin(intent = expired))
        assertTrue(peer.sent.isEmpty())
        assertUntrusted()
    }

    @Test fun identityAndFingerprintAreRequired() {
        peer.remoteDeviceId = null
        assertFalse(begin())
        peer.remoteDeviceId = "pc"
        peer.remoteFingerprint = ""
        assertFalse(begin())
        assertUntrusted()
    }

    @Test fun changedCertificateFails() {
        outgoing()
        peer.remoteFingerprint = "EE"
        assertFalse(manager.remoteAccepted(peer))
        assertUntrusted()
    }

    @Test fun changedIdFails() {
        outgoing()
        peer.remoteDeviceId = "other"
        assertFalse(manager.remoteAccepted(peer))
        assertUntrusted()
    }

    @Test fun closedSocketFailsEvenBeforeDisconnectCallback() {
        outgoing()
        peer.availableForPairing = false
        assertFalse(manager.remoteAccepted(peer))
        assertUntrusted()
    }

    @Test fun deadlineIsEnforcedEvenIfTimerHasNotRun() {
        outgoing()
        elapsed = Packet.PAIRING_TIMEOUT_MS
        assertFalse(manager.remoteAccepted(peer))
        assertUntrusted()
    }

    @Test fun slowConnectDoesNotRestartApprovalDeadline() {
        val intent = requireNotNull(manager.reserveOutgoing("pc"))
        elapsed = Packet.PAIRING_TIMEOUT_MS - 1
        assertTrue(begin(intent = intent))
        dispatcher.scheduler.runCurrent()
        elapsed++
        dispatcher.scheduler.advanceTimeBy(1)
        dispatcher.scheduler.runCurrent()
        assertFalse(peer.availableForPairing)
        assertFalse(manager.remoteAccepted(peer))
        assertUntrusted()
    }

    @Test fun approvalThatExpiresDuringWriteCannotPersistTrust() {
        assertTrue(begin())
        peer.duringWrite = { elapsed = Packet.PAIRING_TIMEOUT_MS }
        assertFalse(manager.approve(manager.pairingState.value as PairingState.IncomingRequest))
        assertUntrusted()
    }

    @Test fun timeoutClosesPeerAndDuplicateCannotExtendIt() {
        assertTrue(begin())
        val request = manager.pairingState.value as PairingState.IncomingRequest
        dispatcher.scheduler.advanceTimeBy(Packet.PAIRING_TIMEOUT_MS - 1)
        assertFalse(begin())
        dispatcher.scheduler.advanceTimeBy(1)
        dispatcher.scheduler.runCurrent()
        assertFalse(peer.availableForPairing)
        assertFalse(manager.approve(request))
        assertTrue(manager.pairingState.value is PairingState.Failed)
        assertUntrusted()
    }

    @Test fun unsuccessfulRequestWriteDoesNotAuthorizeEvenAnImmediateReply() {
        peer.canWrite = false
        peer.duringWrite = { assertFalse(manager.remoteAccepted(peer)) }
        assertFalse(begin(intent = requireNotNull(manager.reserveOutgoing(null))))
        assertFalse(manager.remoteAccepted(peer))
        assertUntrusted()
    }

    @Test fun unsuccessfulApprovalWriteCannotPersistTrust() {
        assertTrue(begin())
        peer.canWrite = false
        assertFalse(manager.approve(manager.pairingState.value as PairingState.IncomingRequest))
        assertUntrusted()
    }

    @Test fun disconnectDuringApprovalCannotPersistTrust() {
        assertTrue(begin())
        peer.duringWrite = { manager.disconnected(peer) }
        assertFalse(manager.approve(manager.pairingState.value as PairingState.IncomingRequest))
        assertUntrusted()
    }

    @Test fun storageFailureCannotActivateDevice() {
        folder.newFolder("paired_devices.json.tmp")
        outgoing()
        assertFalse(manager.remoteAccepted(peer))
        assertUntrusted()
    }

    @Test fun wakeOnLanCannotCreateTrustOrRewritePermissions() {
        outgoing()
        assertTrue(manager.remoteAccepted(peer))
        val device = requireNotNull(manager.getPairedDevice("pc"))
        assertTrue(manager.updateMacAddress(device.copy(enabledPlugins = emptySet()), "test-mac"))
        assertEquals(setOf("media"), manager.getPairedDevice("pc")?.enabledPlugins)
        manager.unpairDevice("pc")
        assertFalse(manager.updateMacAddress(device, "test-mac"))
        assertFalse(load().isDevicePaired("pc"))
    }
}
