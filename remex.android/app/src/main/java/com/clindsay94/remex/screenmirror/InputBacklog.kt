package com.clindsay94.remex.screenmirror

import java.util.concurrent.atomic.AtomicInteger

/** The PC's own InputMaxAgeMs: an input that waited longer than this on the phone is not performed. */
const val INPUT_MAX_AGE_MS = 750L

/** A PC input with the phone's uptime when it was queued. */
data class QueuedInput(val input: PhoneScreenInbound.Input, val queuedAtMs: Long)

/** A lost touch up or cancel leaves a finger down on the phone, so no limit ever drops one (as on the PC). */
val PhoneScreenInbound.Input.isTouchLift: Boolean
    get() = kind == InputKind.TOUCH && (phase == TouchPhase.UP || phase == TouchPhase.CANCEL)

fun QueuedInput.isStaleAt(nowMs: Long): Boolean = !input.isTouchLift && nowMs - queuedAtMs > INPUT_MAX_AGE_MS

/** At most [capacity] inputs wait to be performed; lifts are always let in and take no place. Thread-safe. */
class InputAdmission(private val capacity: Int) {
    private val waiting = AtomicInteger()

    fun admit(input: PhoneScreenInbound.Input): Boolean {
        if (input.isTouchLift) return true
        if (waiting.incrementAndGet() <= capacity) return true
        waiting.decrementAndGet()
        return false
    }

    fun taken(input: PhoneScreenInbound.Input) {
        if (!input.isTouchLift) waiting.decrementAndGet()
    }
}

/** [coalesceScrolls] over a queued batch; a merged scroll keeps its newest part's seq, so its queue time too. */
fun coalesceQueued(batch: List<QueuedInput>): List<QueuedInput> {
    val queuedAt = batch.associate { (it.input.sessionId to it.input.seq) to it.queuedAtMs }
    return coalesceScrolls(batch.map { it.input }).map { QueuedInput(it, queuedAt.getValue(it.sessionId to it.seq)) }
}
