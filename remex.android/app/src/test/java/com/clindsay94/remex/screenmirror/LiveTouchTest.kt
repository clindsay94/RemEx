package com.clindsay94.remex.screenmirror

import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class LiveTouchTest {
    private class Timer(val due: Long, val block: () -> Unit) {
        var cancelled = false
    }

    private var now = 0L
    private var refuse: (TouchSegment) -> Boolean = { false }
    private val dispatched = mutableListOf<Pair<TouchSegment, Long>>()
    private val timers = mutableListOf<Timer>()
    private val scheduler =
        MirrorScheduler { ms, block ->
            val timer = Timer(now + ms, block)
            timers += timer
            MirrorScheduler.Cancel { timer.cancelled = true }
        }
    private val touch =
        LiveTouch(
            injector = { segment, token -> if (refuse(segment)) false else dispatched.add(segment to token) },
            scheduler = scheduler,
        ) { now }

    private fun segments() = dispatched.map { it.first }

    private fun complete(ok: Boolean = true) = touch.onSegmentDone(dispatched.last().second, ok)

    private fun advance(ms: Long) {
        now += ms
        for (t in timers.toList()) {
            if (!t.cancelled && t.due <= now) {
                t.cancelled = true
                t.block()
            }
        }
    }

    private fun seg(fx: Float, fy: Float, tx: Float = fx, ty: Float = fy, first: Boolean = false, last: Boolean = false) =
        TouchSegment(fx, fy, tx, ty, TOUCH_SEGMENT_MS, first, last)

    private fun assertContinuous() {
        val all = segments()
        for (i in 1 until all.size) {
            if (all[i].first) continue
            assertEquals("segment $i starts where ${i - 1} ended", all[i - 1].toX to all[i - 1].toY, all[i].fromX to all[i].fromY)
        }
    }

    // Android rounds each point to a whole pixel, injects nothing for a continuation that then neither moves nor
    // lifts, and cancels it with the finger still down (RemEx-mvikw).
    @After
    fun everyContinuation_movesAWholePixelOrLifts() {
        for ((s, _) in dispatched) {
            if (s.first || s.last) continue
            val moves = Math.round(s.fromX) != Math.round(s.toX) || Math.round(s.fromY) != Math.round(s.toY)
            assertTrue("a continuation Android would not inject was sent: $s", moves)
        }
    }

    @Test
    fun subPixelMove_waits_untilTheFingerReachesTheNextPixel() {
        touch.onTouch(TouchPhase.DOWN, 100f, 100f)
        complete()
        touch.onTouch(TouchPhase.MOVE, 100.2f, 100f)
        assertEquals(1, segments().size)
        touch.onTouch(TouchPhase.MOVE, 101.2f, 100f)
        complete()
        touch.onTouch(TouchPhase.UP, 101.2f, 100f)
        complete()
        assertEquals(
            listOf(
                seg(100f, 100f, first = true),
                seg(100f, 100f, 101.2f, 100f),
                seg(101.2f, 100f, last = true),
            ),
            segments(),
        )
        assertFalse(touch.held)
    }

    @Test
    fun cancelledLift_ofAFingerAtRest_stillStartsTheDownThatAskedForIt() {
        touch.onTouch(TouchPhase.DOWN, 1f, 1f)
        complete()
        touch.onTouch(TouchPhase.DOWN, 9f, 9f)
        assertEquals(seg(1f, 1f, last = true), segments().last())
        complete(ok = false)
        assertEquals(seg(9f, 9f, first = true), segments().last())
        assertTrue(touch.held)
    }

    @Test
    fun downMoveUp_isOneContinuedStroke_inOrder() {
        touch.onTouch(TouchPhase.DOWN, 100f, 200f)
        assertEquals(listOf(seg(100f, 200f, first = true)), segments())
        assertTrue(touch.held)

        complete()
        touch.onTouch(TouchPhase.MOVE, 150f, 250f)
        complete()
        touch.onTouch(TouchPhase.UP, 160f, 260f)
        assertTrue(touch.held)
        complete()

        assertEquals(
            listOf(
                seg(100f, 200f, first = true),
                seg(100f, 200f, 150f, 250f),
                seg(150f, 250f, 160f, 260f, last = true),
            ),
            segments(),
        )
        assertFalse(touch.held)
        assertContinuous()
    }

    @Test
    fun click_isTheDownThenTheLift_withNothingBetween() {
        touch.onTouch(TouchPhase.DOWN, 300f, 400f)
        complete()
        advance(100)
        assertEquals(1, segments().size)
        touch.onTouch(TouchPhase.UP, 300f, 400f)
        complete()
        assertEquals(listOf(seg(300f, 400f, first = true), seg(300f, 400f, last = true)), segments())
        assertFalse(touch.held)
    }

    @Test
    fun movesWhileASegmentRuns_coalesceToTheLatest() {
        touch.onTouch(TouchPhase.DOWN, 0f, 0f)
        touch.onTouch(TouchPhase.MOVE, 10f, 10f)
        touch.onTouch(TouchPhase.MOVE, 20f, 20f)
        touch.onTouch(TouchPhase.MOVE, 30f, 40f)
        // The first segment is still on screen, so nothing else may be dispatched over it.
        assertEquals(1, segments().size)
        complete()
        assertEquals(listOf(seg(0f, 0f, first = true), seg(0f, 0f, 30f, 40f)), segments())
    }

    @Test
    fun stillPointer_sendsNothing_andTheFingerStaysDown() {
        touch.onTouch(TouchPhase.DOWN, 300f, 400f)
        complete()
        advance(TOUCH_WATCHDOG_MS - 1)
        assertEquals(1, segments().size)
        assertTrue(touch.held)

        touch.onTouch(TouchPhase.MOVE, 300f, 410f)
        assertEquals(seg(300f, 400f, 300f, 410f), segments().last())
    }

    @Test
    fun upBeforeTheFirstSegmentEnds_movesThereThenLifts() {
        touch.onTouch(TouchPhase.DOWN, 10f, 10f)
        touch.onTouch(TouchPhase.UP, 40f, 50f)
        complete()
        complete()
        assertEquals(listOf(seg(10f, 10f, first = true), seg(10f, 10f, 40f, 50f, last = true)), segments())
        assertFalse(touch.held)
    }

    @Test
    fun cancel_liftsWhereTheFingerIs_ignoringItsPoint() {
        touch.onTouch(TouchPhase.DOWN, 10f, 10f)
        touch.onTouch(TouchPhase.MOVE, 50f, 60f)
        complete()
        touch.onTouch(TouchPhase.CANCEL, 900f, 900f)
        complete()
        complete()
        assertEquals(seg(50f, 60f, last = true), segments().last())
        assertEquals(3, segments().size)
        assertFalse(touch.held)
    }

    @Test
    fun noMessageFor1500ms_liftsInPlace() {
        touch.onTouch(TouchPhase.DOWN, 5f, 5f)
        complete()
        advance(TOUCH_WATCHDOG_MS - 1)
        assertFalse(segments().last().last)
        advance(1)
        assertEquals(seg(5f, 5f, last = true), segments().last())
        complete()
        assertFalse(touch.held)
    }

    @Test
    fun keepAliveMove_resetsTheWatchdog() {
        touch.onTouch(TouchPhase.DOWN, 5f, 5f)
        complete()
        while (now < 2_900) {
            advance(TOUCH_SEGMENT_MS)
            if (now % 390 < TOUCH_SEGMENT_MS) touch.onTouch(TouchPhase.MOVE, 5f, 5f)
        }
        assertTrue(touch.held)
        assertEquals(1, segments().size)
    }

    @Test
    fun release_liftsInPlace_andLaterMovesAreIgnored() {
        touch.release()
        assertTrue(segments().isEmpty())

        touch.onTouch(TouchPhase.DOWN, 7f, 8f)
        complete()
        touch.release()
        assertEquals(seg(7f, 8f, last = true), segments().last())
        complete()
        val count = segments().size
        touch.onTouch(TouchPhase.MOVE, 70f, 80f)
        touch.onTouch(TouchPhase.UP, 70f, 80f)
        assertEquals(count, segments().size)
        assertFalse(touch.held)
    }

    @Test
    fun segmentCancelledOnScreen_liftsTheFinger_thenIgnoresTheTouch_untilTheNextDown() {
        touch.onTouch(TouchPhase.DOWN, 1f, 2f)
        complete()
        touch.onTouch(TouchPhase.MOVE, 5f, 5f)
        complete(ok = false)
        // Android may have refused it with the finger still down, so a lift follows rather than nothing.
        assertEquals(seg(5f, 5f, last = true), segments().last())
        val count = segments().size
        touch.onTouch(TouchPhase.MOVE, 3f, 4f)
        touch.onTouch(TouchPhase.UP, 3f, 4f)
        assertEquals(count, segments().size)
        complete()
        assertFalse(touch.held)
        touch.onTouch(TouchPhase.CANCEL, 3f, 4f)
        assertEquals(count, segments().size)

        touch.onTouch(TouchPhase.DOWN, 9f, 9f)
        assertEquals(seg(9f, 9f, first = true), segments().last())
    }

    @Test
    fun firstSegmentCancelled_isLiftedToo() {
        touch.onTouch(TouchPhase.DOWN, 1f, 2f)
        complete(ok = false)
        assertEquals(seg(1f, 2f, last = true), segments().last())
        complete()
        assertFalse(touch.held)
    }

    @Test
    fun cancelledLiftAfterACancel_isNotRetried() {
        touch.onTouch(TouchPhase.DOWN, 1f, 2f)
        complete()
        touch.onTouch(TouchPhase.MOVE, 5f, 5f)
        complete(ok = false)
        complete(ok = false)
        assertEquals(3, segments().size)
        assertFalse(touch.held)
    }

    @Test
    fun refusedContinuation_liftsFromWhereTheFingerWas() {
        touch.onTouch(TouchPhase.DOWN, 1f, 1f)
        complete()
        refuse = { !it.last }
        touch.onTouch(TouchPhase.MOVE, 40f, 40f)
        assertEquals(listOf(seg(1f, 1f, first = true), seg(1f, 1f, last = true)), segments())
        assertTrue(touch.held)
        complete()
        assertFalse(touch.held)
    }

    @Test
    fun refusedLift_dropsTheTouch() {
        touch.onTouch(TouchPhase.DOWN, 1f, 1f)
        complete()
        refuse = { true }
        touch.onTouch(TouchPhase.UP, 1f, 1f)
        assertFalse(touch.held)
    }

    @Test
    fun moveUpCancel_withNothingHeld_doNothing() {
        touch.onTouch(TouchPhase.MOVE, 1f, 1f)
        touch.onTouch(TouchPhase.UP, 1f, 1f)
        touch.onTouch(TouchPhase.CANCEL, 1f, 1f)
        assertTrue(segments().isEmpty())
        assertFalse(touch.held)
    }

    @Test
    fun downWhileHeld_liftsTheOldTouchFirst_thenStartsTheNewOne() {
        touch.onTouch(TouchPhase.DOWN, 100f, 100f)
        complete()
        touch.onTouch(TouchPhase.DOWN, 500f, 500f)
        // Belongs to the new touch, not the one lifting.
        touch.onTouch(TouchPhase.MOVE, 520f, 530f)
        assertEquals(seg(100f, 100f, last = true), segments().last())
        complete()
        assertEquals(seg(500f, 500f, first = true), segments().last())
        complete()
        assertEquals(seg(500f, 500f, 520f, 530f), segments().last())
        assertTrue(touch.held)
        assertContinuous()
    }

    @Test
    fun cancelOfAQueuedDown_neverStartsIt() {
        touch.onTouch(TouchPhase.DOWN, 1f, 1f)
        complete()
        touch.onTouch(TouchPhase.DOWN, 2f, 2f)
        touch.onTouch(TouchPhase.CANCEL, 2f, 2f)
        assertEquals(seg(1f, 1f, last = true), segments().last())
        complete()
        assertEquals(2, segments().size)
        assertFalse(touch.held)
    }

    @Test
    fun refusedDispatch_dropsTheTouch() {
        refuse = { true }
        touch.onTouch(TouchPhase.DOWN, 1f, 1f)
        assertFalse(touch.held)
        refuse = { false }
        touch.onTouch(TouchPhase.MOVE, 2f, 2f)
        assertTrue(segments().isEmpty())
    }

    @Test
    fun lostCallback_liftsTheFingerInsteadOfForgettingIt() {
        touch.onTouch(TouchPhase.DOWN, 1f, 1f)
        val stale = dispatched.last().second
        // An up not yet on screen must not move the finger once its segment has been given up on.
        touch.onTouch(TouchPhase.UP, 50f, 50f)
        advance(TOUCH_SEGMENT_MS + TOUCH_STALL_GRACE_MS - 1)
        assertEquals(1, segments().size)
        advance(1)
        assertEquals(seg(1f, 1f, last = true), segments().last())
        assertTrue(touch.held)
        // The lost segment's callback, arriving after all, changes nothing.
        touch.onSegmentDone(stale, completed = true)
        assertEquals(2, segments().size)
        complete()
        assertFalse(touch.held)
    }

    @Test
    fun lostCallbackOnTheLift_countsAsLifted() {
        touch.onTouch(TouchPhase.DOWN, 1f, 1f)
        complete()
        touch.onTouch(TouchPhase.UP, 2f, 2f)
        assertTrue(segments().last().last)
        advance(TOUCH_SEGMENT_MS + TOUCH_STALL_GRACE_MS)
        assertFalse(touch.held)
        assertEquals(2, segments().size)
        touch.onTouch(TouchPhase.DOWN, 4f, 4f)
        assertEquals(seg(4f, 4f, first = true), segments().last())
    }

    @Test
    fun lostCallback_thenReleaseOrCancel_stillLifts() {
        for (lift in listOf<() -> Unit>({ touch.release() }, { touch.onTouch(TouchPhase.CANCEL, 0f, 0f) })) {
            touch.onTouch(TouchPhase.DOWN, 1f, 1f)
            advance(TOUCH_SEGMENT_MS + TOUCH_STALL_GRACE_MS)
            // The stall itself put a lift on screen; control going away while it runs must not lose it.
            lift()
            assertEquals(seg(1f, 1f, last = true), segments().last())
            complete()
            assertFalse(touch.held)
        }
    }

    @Test
    fun releaseBeforeAnUpReachesTheScreen_liftsInPlace() {
        touch.onTouch(TouchPhase.DOWN, 1f, 1f)
        touch.onTouch(TouchPhase.UP, 50f, 60f)
        touch.release()
        complete()
        assertEquals(seg(1f, 1f, last = true), segments().last())
        complete()
        assertEquals(2, segments().size)
        assertFalse(touch.held)
    }

    @Test
    fun cancelledLift_stillStartsADownThatCameDuringIt() {
        touch.onTouch(TouchPhase.DOWN, 1f, 1f)
        complete()
        touch.onTouch(TouchPhase.UP, 1f, 1f)
        touch.onTouch(TouchPhase.DOWN, 9f, 9f)
        complete(ok = false)
        assertEquals(seg(9f, 9f, first = true), segments().last())
        assertTrue(touch.held)
    }

    @Test
    fun cancelledSegment_dropsADownThatCameBeforeIt_butStillLifts() {
        touch.onTouch(TouchPhase.DOWN, 1f, 1f)
        complete()
        touch.onTouch(TouchPhase.MOVE, 5f, 5f)
        touch.onTouch(TouchPhase.DOWN, 9f, 9f)
        complete(ok = false)
        assertEquals(seg(5f, 5f, last = true), segments().last())
        complete()
        assertEquals(3, segments().size)
        assertFalse(touch.held)
    }

    @Test
    fun lifting_isTrueOnlyWhileTheLastFingerIsComingUp() {
        assertFalse(touch.lifting)
        touch.onTouch(TouchPhase.DOWN, 1f, 1f)
        complete()
        assertFalse(touch.lifting)
        touch.onTouch(TouchPhase.UP, 2f, 2f)
        assertTrue(touch.lifting)
        touch.onTouch(TouchPhase.DOWN, 3f, 3f)
        // Another touch waits behind the lift, so waiting for it would not free the screen.
        assertFalse(touch.lifting)
        touch.onTouch(TouchPhase.CANCEL, 3f, 3f)
        assertTrue(touch.lifting)
        complete()
        complete()
        assertFalse(touch.lifting)
        assertFalse(touch.held)
    }

    @Test
    fun abandon_forgetsTheTouch_withoutDispatching() {
        touch.onTouch(TouchPhase.DOWN, 1f, 1f)
        val stale = dispatched.last().second
        touch.abandon()
        assertFalse(touch.held)
        assertEquals(1, segments().size)

        touch.onTouch(TouchPhase.DOWN, 4f, 4f)
        assertEquals(seg(4f, 4f, first = true), segments().last())
        // The abandoned segment's callback must not advance the new touch.
        touch.onSegmentDone(stale, completed = true)
        assertEquals(2, segments().size)
    }
}
