package com.clindsay94.remex.ui.screens

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** When the PC card plays "your PC is back" (live link C, RemEx-d1od5). */
class PcArrivalTrackerTest {
    private var now = 1_000_000L
    private val tracker = PcArrivalTracker(nowMs = { now })

    private val minute = 60_000L

    @Test
    fun `the first connect of a process is never an arrival`() {
        now += 60 * minute
        assertFalse(tracker.onConnectionChanged(true))
    }

    @Test
    fun `a connect after ten minutes away is an arrival`() {
        tracker.onConnectionChanged(true)
        tracker.onConnectionChanged(false)
        now += 10 * minute
        assertTrue(tracker.onConnectionChanged(true))
    }

    @Test
    fun `a connect after just under ten minutes away is not`() {
        tracker.onConnectionChanged(true)
        tracker.onConnectionChanged(false)
        now += PcArrivalTracker.MIN_ABSENCE_MS - 1
        assertFalse(tracker.onConnectionChanged(true))
    }

    @Test
    fun `a quick reconnect or host switch stays quiet`() {
        tracker.onConnectionChanged(true)
        now += 30 * minute
        tracker.onConnectionChanged(false)
        now += 200
        assertFalse(tracker.onConnectionChanged(true))
    }

    @Test
    fun `a disconnect that started before the first connect does not count`() {
        // Offline from the start, then connected an hour later: still the process's first connect.
        tracker.onConnectionChanged(false)
        now += 60 * minute
        assertFalse(tracker.onConnectionChanged(true))
    }

    @Test
    fun `repeating the same state changes nothing`() {
        tracker.onConnectionChanged(true)
        tracker.onConnectionChanged(false)
        now += 5 * minute
        // A second disconnect report (an error after the close) must not restart the absence.
        tracker.onConnectionChanged(false)
        now += 5 * minute
        assertTrue(tracker.onConnectionChanged(true))
        // And a second connect report is not a second arrival.
        assertFalse(tracker.onConnectionChanged(true))
    }

    @Test
    fun `each long absence is its own arrival`() {
        tracker.onConnectionChanged(true)
        tracker.onConnectionChanged(false)
        now += 15 * minute
        assertTrue(tracker.onConnectionChanged(true))
        tracker.onConnectionChanged(false)
        now += minute
        assertFalse(tracker.onConnectionChanged(true))
        tracker.onConnectionChanged(false)
        now += 11 * minute
        assertTrue(tracker.onConnectionChanged(true))
    }
}
