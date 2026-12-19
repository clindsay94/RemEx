package com.clindsay94.remex.screenmirror

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertTrue
import org.junit.Test

/** The service's segment adapter, driven through a fake platform: what it starts, what it continues, what it reports. */
class ContinuedStrokesTest {
    private class FakeStroke(val segment: TouchSegment, val willContinue: Boolean, val previous: FakeStroke?) {
        init {
            // The platform refuses to continue a stroke that said it would not.
            check(previous == null || previous.willContinue) { "continuing a stroke that ended" }
        }
    }

    private var accept = true
    private var throwOnExtend = false
    private val sent = mutableListOf<Pair<FakeStroke, (Boolean) -> Unit>>()
    private val reports = mutableListOf<Pair<Long, Boolean>>()
    private val strokes =
        ContinuedStrokes<FakeStroke>(
            start = { segment, willContinue -> FakeStroke(segment, willContinue, null) },
            extend = { previous, segment, willContinue ->
                if (throwOnExtend) throw IllegalArgumentException("path bounds")
                FakeStroke(segment, willContinue, previous)
            },
            dispatch = { stroke, done ->
                if (accept) sent += stroke to done
                accept
            },
            report = { token, completed -> reports += token to completed },
        )

    private fun seg(x: Float, first: Boolean = false, last: Boolean = false) = TouchSegment(x, x, x, x, TOUCH_SEGMENT_MS, first, last)

    @Test
    fun firstStarts_laterSegmentsContinueTheOneBefore_lastStopsContinuing() {
        assertTrue(strokes.dispatch(seg(1f, first = true), 1))
        assertTrue(strokes.dispatch(seg(1f), 2))
        assertTrue(strokes.dispatch(seg(1f, last = true), 3))

        val (first, second, lift) = sent.map { it.first }
        assertNull(first.previous)
        assertTrue(first.willContinue)
        assertSame(first, second.previous)
        assertTrue(second.willContinue)
        assertSame(second, lift.previous)
        assertFalse(lift.willContinue)
    }

    @Test
    fun afterALift_onlyAFreshStrokeCanBeSent() {
        strokes.dispatch(seg(1f, first = true, last = false), 1)
        strokes.dispatch(seg(1f, last = true), 2)
        assertFalse(strokes.dispatch(seg(2f), 3))
        assertEquals(2, sent.size)
        assertTrue(strokes.dispatch(seg(2f, first = true), 4))
        assertNull(sent.last().first.previous)
    }

    @Test
    fun refusedDispatch_leavesTheStrokeBeforeIt_forTheLiftToContinue() {
        strokes.dispatch(seg(1f, first = true), 1)
        accept = false
        assertFalse(strokes.dispatch(seg(1f), 2))
        accept = true
        assertTrue(strokes.dispatch(seg(1f, last = true), 3))
        assertEquals(2, sent.size)
        assertSame(sent[0].first, sent[1].first.previous)
    }

    @Test
    fun builderOrDispatchThatThrows_isASegmentNotSent() {
        strokes.dispatch(seg(1f, first = true), 1)
        throwOnExtend = true
        assertFalse(strokes.dispatch(seg(1f), 2))
        throwOnExtend = false

        val throwing =
            ContinuedStrokes<FakeStroke>(
                start = { segment, willContinue -> FakeStroke(segment, willContinue, null) },
                extend = { previous, segment, willContinue -> FakeStroke(segment, willContinue, previous) },
                dispatch = { _, _ -> throw IllegalStateException("connection gone") },
                report = { _, _ -> },
            )
        assertFalse(throwing.dispatch(seg(1f, first = true), 1))
    }

    @Test
    fun callbacks_reportTheirOwnToken() {
        strokes.dispatch(seg(1f, first = true), 7)
        strokes.dispatch(seg(1f), 8)
        sent[1].second(false)
        sent[0].second(true)
        assertEquals(listOf(8L to false, 7L to true), reports)
    }

    @Test
    fun liveTouchThroughTheAdapter_isOneChainedFinger() {
        lateinit var touch: LiveTouch
        val chain = mutableListOf<Pair<FakeStroke, (Boolean) -> Unit>>()
        val adapter =
            ContinuedStrokes<FakeStroke>(
                start = { segment, willContinue -> FakeStroke(segment, willContinue, null) },
                extend = { previous, segment, willContinue -> FakeStroke(segment, willContinue, previous) },
                dispatch = { stroke, done -> chain.add(stroke to done) },
                report = { token, completed -> touch.onSegmentDone(token, completed) },
            )
        touch = LiveTouch(adapter, { _, _ -> MirrorScheduler.Cancel {} }) { 0L }

        touch.onTouch(TouchPhase.DOWN, 10f, 10f)
        chain.last().second(true)
        touch.onTouch(TouchPhase.MOVE, 20f, 30f)
        chain.last().second(true)
        touch.onTouch(TouchPhase.UP, 20f, 30f)
        chain.last().second(true)

        assertFalse(touch.held)
        assertEquals(3, chain.size)
        for (i in 1 until chain.size) assertSame(chain[i - 1].first, chain[i].first.previous)
        assertFalse(chain.last().first.willContinue)
        assertEquals(20f, chain.last().first.segment.toX)
    }

    /**
     * Android's MotionEventInjector rules for a continued stroke, as of API 37: points are rounded to whole pixels; a
     * continuation that then neither moves nor ends injects nothing and is cancelled with the finger left down; one
     * that continues a stroke it no longer holds is cancelled and the held finger gets ACTION_CANCEL.
     */
    private class FakeInjector {
        var down = false
        var held: FakeStroke? = null
        val events = mutableListOf<String>()
        val pending = mutableListOf<(Boolean) -> Unit>()
        var refuseNextMove = false

        fun dispatch(stroke: FakeStroke, done: (Boolean) -> Unit): Boolean {
            val s = stroke.segment
            val moves = Math.round(s.fromX) != Math.round(s.toX) || Math.round(s.fromY) != Math.round(s.toY)
            when {
                stroke.previous == null -> {
                    if (down) events += "CANCEL"
                    events += "DOWN"
                    down = true
                }
                stroke.previous !== held -> {
                    if (down) events += "CANCEL"
                    down = false
                    pending += { _ -> done(false) }
                    return true
                }
                !moves && stroke.willContinue || refuseNextMove && moves -> {
                    // Nothing is injected, but Android now tracks the finger under this stroke.
                    refuseNextMove = false
                    held = stroke
                    pending += { _ -> done(false) }
                    return true
                }
                else -> if (moves) events += "MOVE"
            }
            if (!stroke.willContinue) {
                events += "UP"
                down = false
            }
            held = stroke.takeIf { it.willContinue }
            pending += done
            return true
        }

        fun runAll() {
            while (pending.isNotEmpty()) pending.removeAt(0)(true)
        }
    }

    private fun liveTouchOn(android: FakeInjector, now: () -> Long = { 0L }): LiveTouch {
        lateinit var touch: LiveTouch
        val adapter =
            ContinuedStrokes<FakeStroke>(
                start = { segment, willContinue -> FakeStroke(segment, willContinue, null) },
                extend = { previous, segment, willContinue -> FakeStroke(segment, willContinue, previous) },
                dispatch = android::dispatch,
                report = { token, completed -> touch.onSegmentDone(token, completed) },
            )
        touch = LiveTouch(adapter, { _, _ -> MirrorScheduler.Cancel {} }, now)
        return touch
    }

    @Test
    fun click_isADownThenAnUp_onAndroid() {
        val android = FakeInjector()
        var now = 0L
        val touch = liveTouchOn(android) { now }
        touch.onTouch(TouchPhase.DOWN, 300f, 400f)
        android.runAll()
        now = 100
        touch.onTouch(TouchPhase.UP, 300f, 400f)
        android.runAll()

        assertEquals(listOf("DOWN", "UP"), android.events)
        assertFalse(android.down)
        assertFalse(touch.held)
    }

    @Test
    fun drag_isDownMovesUp_onAndroid() {
        val android = FakeInjector()
        val touch = liveTouchOn(android)
        touch.onTouch(TouchPhase.DOWN, 0f, 0f)
        android.runAll()
        for (y in 1..5) {
            touch.onTouch(TouchPhase.MOVE, 0f, y * 10f)
            android.runAll()
        }
        touch.onTouch(TouchPhase.UP, 0f, 60f)
        android.runAll()

        assertEquals(listOf("DOWN") + List(6) { "MOVE" } + "UP", android.events)
        assertFalse(android.down)
    }

    @Test
    fun slowDrag_inSubPixelSteps_staysDown_untilTheUp_onAndroid() {
        val android = FakeInjector()
        val touch = liveTouchOn(android)
        touch.onTouch(TouchPhase.DOWN, 100f, 100f)
        android.runAll()
        for (x in listOf(100.2f, 101.2f, 101.5f, 101.7f, 102.9f)) {
            touch.onTouch(TouchPhase.MOVE, x, 100f)
            android.runAll()
            assertTrue("lifted mid-drag at $x: ${android.events}", android.down)
        }
        touch.onTouch(TouchPhase.UP, 102.9f, 100f)
        android.runAll()

        assertEquals(listOf("DOWN", "MOVE", "MOVE", "MOVE", "UP"), android.events)
        assertFalse(android.down)
    }

    @Test
    fun refusedContinuation_stillLiftsTheFinger_onAndroid() {
        val android = FakeInjector()
        val touch = liveTouchOn(android)
        touch.onTouch(TouchPhase.DOWN, 0f, 0f)
        android.runAll()
        android.refuseNextMove = true
        touch.onTouch(TouchPhase.MOVE, 50f, 50f)
        android.runAll()

        assertFalse("the finger was left down: ${android.events}", android.down)
        assertFalse(touch.held)
    }
}
