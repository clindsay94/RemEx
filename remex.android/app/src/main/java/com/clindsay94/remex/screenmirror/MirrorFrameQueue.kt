package com.clindsay94.remex.screenmirror

/**
 * The bounded hand-off between the encoder and the uplink (plan B-T3). Holds wrapped RPXF frames.
 *
 * On overflow the oldest frame goes, and every delta after it is discarded until a keyframe arrives:
 * a delta that follows a gap only paints garbage on the PC. [OfferResult.NeedKeyframe] tells the
 * encoder to ask for one. Thread-safe: the encoder offers, the uplink polls.
 */
class MirrorFrameQueue(
    private val capacity: Int = 6,
    private val clock: () -> Long,
) {
    enum class OfferResult { Queued, Discarded, NeedKeyframe }

    private val lock = Any()
    private val frames = ArrayDeque<ByteArray>()
    private val overflowTimes = ArrayDeque<Long>()
    private var awaitingKeyframe = false

    init {
        require(capacity > 0) { "capacity must be positive" }
    }

    fun offer(frame: ByteArray, keyFrame: Boolean): OfferResult =
        synchronized(lock) {
            if (awaitingKeyframe) {
                if (!keyFrame) return OfferResult.Discarded
                awaitingKeyframe = false
            }
            if (frames.size >= capacity) {
                frames.removeFirst()
                overflowTimes.addLast(clock())
                if (!keyFrame) {
                    awaitingKeyframe = true
                    return OfferResult.NeedKeyframe
                }
            }
            frames.addLast(frame)
            OfferResult.Queued
        }

    fun poll(): ByteArray? = synchronized(lock) { frames.removeFirstOrNull() }

    /** Empties the queue for a new stream (reconfigure), which starts on its own keyframe. */
    fun clear() {
        synchronized(lock) {
            frames.clear()
            awaitingKeyframe = false
        }
    }

    fun overflowsInLast5s(): Int =
        synchronized(lock) {
            val now = clock()
            while (overflowTimes.isNotEmpty() && now - overflowTimes.first() >= OVERFLOW_WINDOW_MS) {
                overflowTimes.removeFirst()
            }
            overflowTimes.size
        }

    private companion object {
        const val OVERFLOW_WINDOW_MS = 5_000L
    }
}
