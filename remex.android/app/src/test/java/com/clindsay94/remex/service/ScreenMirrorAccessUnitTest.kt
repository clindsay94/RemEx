package com.clindsay94.remex.service

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Test

/** What the encoder puts in an RPXF envelope: never over the PC's 4 MiB cap, and keyframes always decodable. */
class ScreenMirrorAccessUnitTest {
    private val sps = byteArrayOf(0, 0, 0, 1, 0x67, 1, 2)
    private val pps = byteArrayOf(0, 0, 0, 1, 0x68, 3)
    private val config = sps + pps
    private val idr = byteArrayOf(0, 0, 0, 1, 0x65, 9, 9)
    private val slice = byteArrayOf(0, 0, 0, 1, 0x41, 7)

    @Test
    fun overFourMiB_isDropped() {
        val big = ByteArray(MAX_ACCESS_UNIT_BYTES + 1)
        assertNull(prepareAccessUnit(big, keyFrame = false, codecConfig = null))
    }

    @Test
    fun exactlyFourMiB_isSent() {
        val limit = ByteArray(MAX_ACCESS_UNIT_BYTES)
        assertSame(limit, prepareAccessUnit(limit, keyFrame = false, codecConfig = null))
        assertEquals(4 * 1024 * 1024, MAX_ACCESS_UNIT_BYTES)
    }

    @Test
    fun keyframeWithoutSps_getsTheCachedConfigPrepended() {
        assertArrayEquals(config + idr, prepareAccessUnit(idr, keyFrame = true, codecConfig = config))
    }

    @Test
    fun keyframeWithSps_andDeltas_areLeftAlone() {
        val withHeader = config + idr
        assertSame(withHeader, prepareAccessUnit(withHeader, keyFrame = true, codecConfig = config))
        assertSame(slice, prepareAccessUnit(slice, keyFrame = false, codecConfig = config))
    }

    @Test
    fun prependingThatCrossesTheCap_isDropped() {
        val nearCap = ByteArray(MAX_ACCESS_UNIT_BYTES - 2).also { idr.copyInto(it) }
        assertNull(prepareAccessUnit(nearCap, keyFrame = true, codecConfig = config))
    }
}
