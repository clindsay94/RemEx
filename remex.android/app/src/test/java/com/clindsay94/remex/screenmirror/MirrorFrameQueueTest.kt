package com.clindsay94.remex.screenmirror

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class MirrorFrameQueueTest {
    private var now = 0L
    private val queue = MirrorFrameQueue(capacity = 3, clock = { now })

    private fun frame(id: Int) = byteArrayOf(id.toByte())

    private fun drain(): List<Int> = generateSequence { queue.poll() }.map { it[0].toInt() }.toList()

    @Test
    fun overflow_dropsQueuedDeltasWhoseReferenceWentWithIt() {
        queue.offer(frame(0), keyFrame = true)
        queue.offer(frame(1), keyFrame = false)
        queue.offer(frame(2), keyFrame = false)

        assertEquals(MirrorFrameQueue.OfferResult.NeedKeyframe, queue.offer(frame(3), keyFrame = false))

        assertEquals(emptyList<Int>(), drain())
    }

    @Test
    fun overflowWithKeyframe_sendsOnlyTheKeyframe() {
        queue.offer(frame(0), keyFrame = true)
        queue.offer(frame(1), keyFrame = false)
        queue.offer(frame(2), keyFrame = false)

        assertEquals(MirrorFrameQueue.OfferResult.Queued, queue.offer(frame(3), keyFrame = true))

        assertEquals(listOf(3), drain())
        assertEquals(1, queue.overflowsInLast5s())
    }

    @Test
    fun afterOverflow_dropsDeltasUntilKeyframe() {
        queue.offer(frame(0), keyFrame = true)
        queue.offer(frame(1), keyFrame = false)
        queue.offer(frame(2), keyFrame = false)
        queue.offer(frame(3), keyFrame = false)
        assertEquals(emptyList<Int>(), drain())

        assertEquals(MirrorFrameQueue.OfferResult.Discarded, queue.offer(frame(4), keyFrame = false))
        assertEquals(MirrorFrameQueue.OfferResult.Discarded, queue.offer(frame(5), keyFrame = false))
        assertEquals(MirrorFrameQueue.OfferResult.Queued, queue.offer(frame(6), keyFrame = true))
        assertEquals(MirrorFrameQueue.OfferResult.Queued, queue.offer(frame(7), keyFrame = false))

        assertEquals(listOf(6, 7), drain())
        assertNull(queue.poll())
    }

    @Test
    fun threeOverflowsIn5s_reported() {
        for (t in listOf(0L, 1_000L, 2_000L)) {
            now = t
            drain()
            repeat(4) { queue.offer(frame(it), keyFrame = true) }
        }

        assertEquals(3, queue.overflowsInLast5s())
        assertEquals(listOf(3), drain())
    }

    @Test
    fun overflowsOlderThan5s_forgotten() {
        now = 1_000
        repeat(4) { queue.offer(frame(it), keyFrame = true) }
        now = 3_000
        drain()
        repeat(4) { queue.offer(frame(it), keyFrame = true) }

        now = 6_000
        assertEquals(1, queue.overflowsInLast5s())
        now = 8_000
        assertEquals(0, queue.overflowsInLast5s())
    }
}
