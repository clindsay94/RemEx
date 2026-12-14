package com.clindsay94.remex

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * The mDNS self-heal may only move the saved address to the SAME PC (RemEx-ctcxv.16). Accepting any
 * paired PC silently retargeted a two-PC user from a sleeping PC A to PC B.
 */
class SelfHealIdentityTest {

    private val pinA = "sha256/AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="
    private val pinB = "sha256/BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB="

    @Test
    fun `a different paired PC is refused`() {
        assertFalse(RemexClientManager.selfHealAccepts(pinA, pinB, null))
        assertFalse(RemexClientManager.selfHealAccepts(pinA, null, pinB))
        assertFalse(RemexClientManager.selfHealAccepts(pinA, pinB, pinB))
    }

    @Test
    fun `the saved PC is accepted under its name or its address`() {
        assertTrue(RemexClientManager.selfHealAccepts(pinA, pinA, null))
        assertTrue(RemexClientManager.selfHealAccepts(pinA, null, pinA))
        assertTrue(RemexClientManager.selfHealAccepts(pinA, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=", null))
    }

    @Test
    fun `no saved pin means nothing to match against`() {
        assertFalse(RemexClientManager.selfHealAccepts(null, pinA, pinA))
        assertFalse(RemexClientManager.selfHealAccepts("  ", pinA, pinA))
        assertFalse(RemexClientManager.selfHealAccepts(pinA, null, null))
    }
}
