package com.clindsay94.remex.screenmirror

/**
 * One piece of a held touch in display pixels. [first] starts the finger, [last] lifts it, and every other piece
 * continues the one before from exactly where it ended.
 */
data class TouchSegment(
    val fromX: Float,
    val fromY: Float,
    val toX: Float,
    val toY: Float,
    val durationMs: Long,
    val first: Boolean,
    val last: Boolean,
)

/** Puts one segment on screen; its outcome must come back through [LiveTouch.onSegmentDone] with [token]. */
fun interface TouchInjector {
    /** False when the segment could not be dispatched at all. */
    fun dispatch(segment: TouchSegment, token: Long): Boolean
}

internal const val TOUCH_SEGMENT_MS = 30L
internal const val TOUCH_WATCHDOG_MS = 1_500L

// A segment whose callback has not come this long after it should have ended is treated as finished.
internal const val TOUCH_STALL_GRACE_MS = 1_000L

// Android rounds every gesture point to a whole pixel (GestureDescription.getPointsForTime).
private fun samePixel(ax: Float, ay: Float, bx: Float, by: Float): Boolean =
    Math.round(ax) == Math.round(bx) && Math.round(ay) == Math.round(by)

/**
 * The PC's held touch, replayed as one continued stroke. A new gesture dispatched while one runs cancels it, so
 * exactly one segment is ever in flight and the next is chosen only when it completes: towards the latest target
 * (moves coalesce), or the lift. A still finger sends nothing and stays down until the pointer moves, lifts or goes
 * quiet. Main thread only; [clock] and [scheduler] are injected so the JVM tests drive time.
 */
class LiveTouch(
    private val injector: TouchInjector,
    private val scheduler: MirrorScheduler,
    private val clock: () -> Long,
) {
    private enum class End { AT_TARGET, IN_PLACE }

    private class Stroke(val startX: Float, val startY: Float) {
        var lastX = startX
        var lastY = startY
        var targetX = startX
        var targetY = startY
        var started = false
        var end: End? = null
    }

    private var stroke: Stroke? = null

    // A down that arrived while [stroke] was still on screen; it starts once that one has lifted.
    private var next: Stroke? = null

    // [next] arrived while the lift itself was on screen, so a cancelled lift does not cancel it.
    private var nextAfterLift = false
    private var inFlight = NONE
    private var inFlightLifts = false
    private var tokens = NONE
    private var stall: MirrorScheduler.Cancel? = null

    // The watchdog while a still finger rests with nothing on screen.
    private var rest: MirrorScheduler.Cancel? = null
    private var lastMessageAt = 0L

    /** True from a `down` until its lift has been put on screen or the touch was dropped. */
    val held: Boolean get() = stroke != null || next != null

    /** True while the held finger is lifting and no other touch waits behind it, so it is about to be free. */
    val lifting: Boolean get() = stroke?.end != null && next == null

    fun onTouch(phase: TouchPhase, x: Float, y: Float) {
        lastMessageAt = clock()
        when (phase) {
            TouchPhase.DOWN -> down(x, y)
            TouchPhase.MOVE ->
                open()?.let {
                    it.targetX = x
                    it.targetY = y
                }
            TouchPhase.UP ->
                open()?.let {
                    it.targetX = x
                    it.targetY = y
                    it.end = End.AT_TARGET
                }
            TouchPhase.CANCEL -> if (next != null) next = null else release()
        }
        // A resting finger has nothing on screen to finish and pump the next segment.
        if (phase == TouchPhase.MOVE || phase == TouchPhase.UP) pump()
    }

    /** Lifts the held touch where it is (control off, the share stopped or changed); nothing when none is held. */
    fun release() {
        next = null
        val current = stroke ?: return
        // An up not yet on screen would still move the finger after control was taken away. A lift already on screen
        // clears the stroke when it ends, so overriding its end changes nothing.
        current.end = End.IN_PLACE
        pump()
    }

    /** Forgets the touch without putting anything on screen: the service is gone or another gesture replaced it. */
    fun abandon() {
        stroke = null
        next = null
        inFlight = NONE
        stall?.cancel()
        stall = null
        rest?.cancel()
        rest = null
    }

    fun onSegmentDone(token: Long, completed: Boolean) {
        if (token == NONE || token != inFlight) return
        inFlight = NONE
        stall?.cancel()
        stall = null
        if (!completed) {
            // Android refuses some continuations without lifting the finger, so a cancelled segment is followed by a
            // lift (harmless if the finger is already gone). Nothing else follows until a down.
            if (!inFlightLifts) {
                liftAfterFailure()
                return
            }
            val after = if (nextAfterLift) next else null
            abandon()
            if (after != null) {
                stroke = after
                pump()
            }
            return
        }
        finishSegment()
    }

    private fun liftAfterFailure() {
        next = null
        stroke?.end = End.IN_PLACE
        pump()
    }

    private fun finishSegment() {
        if (inFlightLifts) {
            stroke = next
            next = null
        }
        pump()
    }

    // A callback that never came: the finger may still be down, so it is lifted rather than forgotten.
    private fun onStalled(token: Long) {
        if (token != inFlight) return
        inFlight = NONE
        stall = null
        if (!inFlightLifts) {
            next = null
            stroke?.end = End.IN_PLACE
        }
        finishSegment()
    }

    private fun down(x: Float, y: Float) {
        val current = stroke
        if (current == null) {
            stroke = Stroke(x, y)
            pump()
            return
        }
        if (current.end == null) current.end = End.IN_PLACE
        next = Stroke(x, y)
        pump()
        // After the pump: a finger at rest has just been given its lift, and this down came for it.
        nextAfterLift = inFlight != NONE && inFlightLifts
    }

    // Moves and ups belong to the newest touch, and none to one that is already lifting.
    private fun open(): Stroke? = (next ?: stroke)?.takeIf { it.end == null }

    private fun pump() {
        val s = stroke ?: return
        if (inFlight != NONE) return
        rest?.cancel()
        rest = null
        val idle = clock() - lastMessageAt
        if (s.started && s.end == null && idle >= TOUCH_WATCHDOG_MS) s.end = End.IN_PLACE
        // Android injects nothing for a continuation that neither moves nor lifts, then cancels it with the finger
        // still down (RemEx-mvikw). A still finger stays down on its own, so nothing is sent until it moves or lifts.
        if (s.started && s.end == null && samePixel(s.targetX, s.targetY, s.lastX, s.lastY)) {
            rest = scheduler.after(TOUCH_WATCHDOG_MS - idle) { pump() }
            return
        }
        val segment =
            when {
                !s.started -> TouchSegment(s.startX, s.startY, s.startX, s.startY, TOUCH_SEGMENT_MS, first = true, last = false)
                s.end == End.IN_PLACE -> TouchSegment(s.lastX, s.lastY, s.lastX, s.lastY, TOUCH_SEGMENT_MS, first = false, last = true)
                else ->
                    TouchSegment(
                        s.lastX, s.lastY, s.targetX, s.targetY, TOUCH_SEGMENT_MS,
                        first = false,
                        last = s.end == End.AT_TARGET,
                    )
            }
        val token = ++tokens
        // State first: an injector may report back before dispatch returns.
        inFlight = token
        inFlightLifts = segment.last
        s.started = true
        s.lastX = segment.toX
        s.lastY = segment.toY
        stall = scheduler.after(segment.durationMs + TOUCH_STALL_GRACE_MS) { onStalled(token) }
        if (!injector.dispatch(segment, token) && inFlight == token) {
            if (segment.first || segment.last) {
                abandon()
                return
            }
            // The finger is still down where the last segment left it.
            inFlight = NONE
            stall?.cancel()
            stall = null
            s.lastX = segment.fromX
            s.lastY = segment.fromY
            liftAfterFailure()
        }
    }

    private companion object {
        const val NONE = 0L
    }
}

/**
 * Turns [TouchSegment]s into one platform stroke that each segment continues, so the app sees one finger rather than
 * a new press per segment. [S] is the platform's stroke type; the three functions are the only platform calls.
 */
class ContinuedStrokes<S : Any>(
    private val start: (segment: TouchSegment, willContinue: Boolean) -> S,
    private val extend: (previous: S, segment: TouchSegment, willContinue: Boolean) -> S,
    private val dispatch: (stroke: S, done: (completed: Boolean) -> Unit) -> Boolean,
    private val report: (token: Long, completed: Boolean) -> Unit,
) : TouchInjector {
    private var continued: S? = null

    override fun dispatch(segment: TouchSegment, token: Long): Boolean {
        val willContinue = !segment.last
        // The builders throw on what they refuse (bounds, a stroke that does not continue); that is a segment not sent.
        val stroke =
            runCatching {
                if (segment.first) {
                    start(segment, willContinue)
                } else {
                    extend(continued ?: error("no stroke to continue"), segment, willContinue)
                }
            }.getOrNull() ?: return false
        val previous = continued
        continued = stroke.takeIf { willContinue }
        val dispatched = runCatching { dispatch(stroke) { completed -> report(token, completed) } }.getOrDefault(false)
        // A segment not sent leaves the one before it as what Android holds, so a lift can still continue it.
        if (!dispatched) continued = previous
        return dispatched
    }
}
