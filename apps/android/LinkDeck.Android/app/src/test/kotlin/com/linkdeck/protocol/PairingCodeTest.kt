package com.linkdeck.protocol

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class PairingCodeTest {

    private val fp1 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"
    private val fp2 = "ca978112ca1bbdcafac231b39a23dc4da786eff8147c4e72b9807785afee48bb"
    private val fp3 = "4e07408562bedb8b60ce05c1decfe3ad16b72230967de01f640b7e4729b49fce"

    @Test
    fun testCodeIsSixDigits() {
        val code = PairingManager.computePairingCode(fp1, fp2)
        assertEquals(6, code.length)
        assertTrue(code.all { it.isDigit() })
    }

    @Test
    fun testOrderIndependence() {
        val codeA = PairingManager.computePairingCode(fp1, fp2)
        val codeB = PairingManager.computePairingCode(fp2, fp1)
        assertEquals("Pairing code must be identical regardless of peer ordering", codeA, codeB)
    }

    @Test
    fun testDeterministicOutput() {
        val code1 = PairingManager.computePairingCode(fp1, fp2)
        val code2 = PairingManager.computePairingCode(fp1, fp2)
        assertEquals(code1, code2)
    }

    @Test
    fun testDifferentPairsProduceDifferentCodes() {
        val codeA = PairingManager.computePairingCode(fp1, fp2)
        val codeB = PairingManager.computePairingCode(fp1, fp3)
        assertNotEquals(codeA, codeB)
    }

    @Test
    fun testCaseInsensitiveFingerprints() {
        val codeLower = PairingManager.computePairingCode(fp1.lowercase(), fp2.lowercase())
        val codeUpper = PairingManager.computePairingCode(fp1.uppercase(), fp2.uppercase())
        assertEquals(codeLower, codeUpper)
    }
}
