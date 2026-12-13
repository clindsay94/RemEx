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
    fun refusedDispatch_leavesNothingToContinue() {
        strokes.dispatch(seg(1f, first = true), 1)
        accept = false
        assertFalse(strokes.dispatch(seg(1f), 2))
        accept = true
        assertFalse(strokes.dispatch(seg(1f), 3))
        assertEquals(1, sent.size)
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
        chain.last().second(true)

        assertFalse(touch.held)
        assertEquals(4, chain.size)
        for (i in 1 until chain.size) assertSame(chain[i - 1].first, chain[i].first.previous)
        assertFalse(chain.last().first.willContinue)
        assertEquals(20f, chain.last().first.segment.toX)
    }
}
