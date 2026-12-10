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
    fun overflow_dropsOldest() {
        queue.offer(frame(0), keyFrame = true)
        queue.offer(frame(1), keyFrame = false)
        queue.offer(frame(2), keyFrame = false)

        assertEquals(MirrorFrameQueue.OfferResult.NeedKeyframe, queue.offer(frame(3), keyFrame = false))

        assertEquals(listOf(1, 2), drain())
    }

    @Test
    fun afterOverflow_dropsDeltasUntilKeyframe() {
        queue.offer(frame(0), keyFrame = true)
        queue.offer(frame(1), keyFrame = false)
        queue.offer(frame(2), keyFrame = false)
        queue.offer(frame(3), keyFrame = false)
        assertEquals(listOf(1, 2), drain())

        assertEquals(MirrorFrameQueue.OfferResult.Discarded, queue.offer(frame(4), keyFrame = false))
        assertEquals(MirrorFrameQueue.OfferResult.Discarded, queue.offer(frame(5), keyFrame = false))
        assertEquals(MirrorFrameQueue.OfferResult.Queued, queue.offer(frame(6), keyFrame = true))
        assertEquals(MirrorFrameQueue.OfferResult.Queued, queue.offer(frame(7), keyFrame = false))

        assertEquals(listOf(6, 7), drain())
        assertNull(queue.poll())
    }

    @Test
    fun threeOverflowsIn5s_reported() {
        repeat(3) { queue.offer(frame(it), keyFrame = true) }
        now = 0
        queue.offer(frame(10), keyFrame = true)
        now = 1_000
        queue.offer(frame(11), keyFrame = true)
        now = 2_000
        queue.offer(frame(12), keyFrame = true)

        assertEquals(3, queue.overflowsInLast5s())
        assertEquals(listOf(10, 11, 12), drain())
    }

    @Test
    fun overflowsOlderThan5s_forgotten() {
        repeat(3) { queue.offer(frame(it), keyFrame = true) }
        now = 1_000
        queue.offer(frame(10), keyFrame = true)
        now = 3_000
        queue.offer(frame(11), keyFrame = true)

        now = 6_000
        assertEquals(1, queue.overflowsInLast5s())
        now = 8_000
        assertEquals(0, queue.overflowsInLast5s())
    }
}
