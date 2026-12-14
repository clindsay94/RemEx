package com.clindsay94.remex.screenmirror

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class InputBacklogTest {
    private fun input(kind: InputKind, seq: Long, phase: TouchPhase? = null, dy: Float? = null) =
        PhoneScreenInbound.Input(
            sessionId = "s",
            seq = seq,
            streamSerial = 1,
            kind = kind,
            x = 0.5f,
            y = 0.5f,
            x2 = null,
            y2 = null,
            durationMs = null,
            dy = dy,
            scale = null,
            keyName = null,
            meta = 0,
            text = null,
            phase = phase,
        )

    private fun touch(seq: Long, phase: TouchPhase) = input(InputKind.TOUCH, seq, phase)

    private fun scroll(seq: Long) = input(InputKind.SCROLL, seq, dy = 1f)

    @Test
    fun fullBacklog_refusesNewInputs_butAlwaysAdmitsALift() {
        val admission = InputAdmission(capacity = 2)
        assertTrue(admission.admit(scroll(1)))
        assertTrue(admission.admit(touch(2, TouchPhase.DOWN)))

        assertFalse(admission.admit(scroll(3)))
        assertFalse(admission.admit(touch(4, TouchPhase.MOVE)))
        assertTrue(admission.admit(touch(5, TouchPhase.UP)))
        assertTrue(admission.admit(touch(6, TouchPhase.CANCEL)))
    }

    @Test
    fun takingAnInput_freesItsPlace_andLiftsTakeNone() {
        val admission = InputAdmission(capacity = 1)
        val first = scroll(1)
        assertTrue(admission.admit(first))
        val lift = touch(2, TouchPhase.UP)
        admission.admit(lift)
        admission.taken(lift)
        assertFalse(admission.admit(scroll(3)))

        admission.taken(first)
        assertTrue(admission.admit(scroll(4)))
    }

    @Test
    fun staleInputs_areDropped_butNeverALift() {
        val now = 10_000L
        val old = now - INPUT_MAX_AGE_MS - 50
        assertTrue(QueuedInput(scroll(1), old).isStaleAt(now))
        assertTrue(QueuedInput(touch(2, TouchPhase.DOWN), old).isStaleAt(now))
        assertFalse(QueuedInput(touch(3, TouchPhase.UP), old).isStaleAt(now))
        assertFalse(QueuedInput(touch(4, TouchPhase.CANCEL), old).isStaleAt(now))
        assertFalse(QueuedInput(scroll(5), now - INPUT_MAX_AGE_MS).isStaleAt(now))
    }

    @Test
    fun coalescedScroll_keepsTheQueueTimeOfItsNewestPart() {
        val tap = input(InputKind.TAP, 3)
        val merged = coalesceQueued(listOf(QueuedInput(scroll(1), 100), QueuedInput(scroll(2), 900), QueuedInput(tap, 950)))

        assertEquals(listOf(2L, 3L), merged.map { it.input.seq })
        assertEquals(2f, merged[0].input.dy!!, 0f)
        assertEquals(listOf(900L, 950L), merged.map { it.queuedAtMs })
    }
}
