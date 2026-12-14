package com.clindsay94.remex.ui

import com.clindsay94.remex.R
import com.clindsay94.remex.ui.screens.PairingBlock
import com.clindsay94.remex.ui.screens.PairingErrors
import com.clindsay94.remex.ui.screens.PairingSurface
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** The wrong-PIN block the PC reports as `ERROR: PAIR_BLOCKED: <seconds>` (RemEx-ctcxv.27). */
class PairingBlockTest {
    private fun seconds(raw: String) = PairingBlock.secondsFrom(PairingErrors.parse(raw))

    @Test
    fun `the native block text parses into its code and seconds`() {
        val failure = PairingErrors.parse("ERROR: PAIR_BLOCKED: 30")
        assertEquals("PAIR_BLOCKED", failure.code)
        assertEquals("30", failure.detail)
        assertEquals(30, seconds("ERROR: PAIR_BLOCKED: 30"))
        assertEquals(900, seconds("ERROR: PAIR_BLOCKED: 900"))
    }

    @Test
    fun `only 1 to 900 whole seconds on a block count`() {
        assertNull(seconds("ERROR: PAIR_BLOCKED: 0"))
        assertNull(seconds("ERROR: PAIR_BLOCKED: 901"))
        assertNull(seconds("ERROR: PAIR_BLOCKED: soon"))
        assertNull(seconds("ERROR: PAIR_REFUSED: 30"))
    }

    @Test
    fun `the time left rounds up and stops at zero`() {
        assertEquals(30, PairingBlock.remainingSeconds(PairingBlock.deadline(1_000, 30), 1_000))
        assertEquals(20, PairingBlock.remainingSeconds(31_000, 11_500))
        assertEquals(1, PairingBlock.remainingSeconds(31_000, 30_999))
        assertEquals(0, PairingBlock.remainingSeconds(31_000, 31_000))
        assertEquals(0, PairingBlock.remainingSeconds(31_000, 40_000))
    }

    @Test
    fun `the wait is shown as minutes and seconds`() {
        assertEquals("0:00", PairingBlock.format(0))
        assertEquals("0:30", PairingBlock.format(30))
        assertEquals("1:00", PairingBlock.format(60))
        assertEquals("15:00", PairingBlock.format(900))
    }

    @Test
    fun `Try again is usable during the wait and after it`() {
        assertTrue(PairingBlock.mayTryAgain(30))
        assertTrue(PairingBlock.mayTryAgain(0))
    }

    @Test
    fun `a block kills the session and says so on both surfaces`() {
        assertTrue(PairingErrors.killsSession("PAIR_BLOCKED"))
        for (surface in PairingSurface.entries)
            assertEquals(R.string.pairing_error_blocked, PairingErrors.messageRes("PAIR_BLOCKED", surface))
    }
}
