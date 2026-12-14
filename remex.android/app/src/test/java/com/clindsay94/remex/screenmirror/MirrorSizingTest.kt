package com.clindsay94.remex.screenmirror

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class MirrorSizingTest {
    private val displays =
        listOf(
            1080 to 2400,
            1440 to 3120,
            1080 to 2340,
            720 to 1600,
            700 to 1000,
            2400 to 1080,
            1000 to 1000,
            600 to 800,
        )

    @Test
    fun dimensions_areMultiplesOf16() {
        for ((w, h) in displays) {
            for (preset in MirrorPreset.entries) {
                val c = mirrorStreamConfig(w, h, preset, 0, 0, 0, softwareEncoder = false)
                val where = "${w}x$h $preset -> ${c.width}x${c.height}"
                assertEquals(where, 0, c.width % 16)
                assertEquals(where, 0, c.height % 16)
                assertTrue(where, c.width >= 16 && c.height >= 16)
            }
        }
    }

    @Test
    fun orientation_followsTheDisplay() {
        val portrait = mirrorStreamConfig(1080, 2400, MirrorPreset.BALANCED, 0, 0, 0, false)
        val landscape = mirrorStreamConfig(2400, 1080, MirrorPreset.BALANCED, 0, 0, 0, false)

        assertEquals(576, portrait.width)
        assertEquals(1280, portrait.height)
        assertEquals(1280, landscape.width)
        assertEquals(576, landscape.height)
    }

    @Test
    fun presetMapping_sharpBalancedBattery() {
        assertPreset(MirrorPreset.SHARP, 1920, 60, 8000)
        assertPreset(MirrorPreset.BALANCED, 1280, 30, 4000)
        assertPreset(MirrorPreset.BATTERY, 960, 15, 2000)

        assertEquals(MirrorPreset.BALANCED, MirrorPreset.SHARP.stepDown())
        assertEquals(MirrorPreset.BATTERY, MirrorPreset.BALANCED.stepDown())
        assertNull(MirrorPreset.BATTERY.stepDown())

        for (preset in MirrorPreset.entries) {
            val c = mirrorStreamConfig(1440, 3120, preset, 0, 0, 0, false)
            assertEquals(preset.longEdge, c.height)
            assertEquals(preset.fps, c.fps)
            assertEquals(preset.bitrateKbps, c.bitrateKbps)
            assertEquals(preset, c.preset)
        }
    }

    @Test
    fun requestCaps_lowerThePreset() {
        val lowered = mirrorStreamConfig(1440, 3120, MirrorPreset.SHARP, 1280, 30, 3000, false)
        assertEquals(1280, lowered.height)
        assertEquals(30, lowered.fps)
        assertEquals(3000, lowered.bitrateKbps)

        val higherThanPreset = mirrorStreamConfig(1440, 3120, MirrorPreset.BATTERY, 1920, 60, 8000, false)
        assertEquals(960, higherThanPreset.height)
        assertEquals(15, higherThanPreset.fps)
        assertEquals(2000, higherThanPreset.bitrateKbps)

        val zeroOrNegative = mirrorStreamConfig(1440, 3120, MirrorPreset.BALANCED, 0, -5, 0, false)
        assertEquals(1280, zeroOrNegative.height)
        assertEquals(30, zeroOrNegative.fps)
        assertEquals(4000, zeroOrNegative.bitrateKbps)
    }

    @Test
    fun software_halvesBitrate() {
        assertEquals(2000, mirrorStreamConfig(1080, 2400, MirrorPreset.BALANCED, 0, 0, 0, true).bitrateKbps)
        assertEquals(1500, mirrorStreamConfig(1080, 2400, MirrorPreset.BALANCED, 0, 0, 3000, true).bitrateKbps)
        assertEquals(4000, mirrorStreamConfig(1080, 2400, MirrorPreset.BALANCED, 0, 0, 0, false).bitrateKbps)
    }

    @Test
    fun neverUpscales() {
        for ((w, h) in displays) {
            val c = mirrorStreamConfig(w, h, MirrorPreset.SHARP, 4000, 0, 0, false)
            val where = "${w}x$h -> ${c.width}x${c.height}"
            assertTrue(where, c.width <= w)
            assertTrue(where, c.height <= h)
        }

        val small = mirrorStreamConfig(720, 1280, MirrorPreset.SHARP, 0, 0, 0, false)
        assertEquals(720, small.width)
        assertEquals(1280, small.height)
    }

    private fun assertPreset(preset: MirrorPreset, longEdge: Int, fps: Int, kbps: Int) {
        assertEquals(longEdge, preset.longEdge)
        assertEquals(fps, preset.fps)
        assertEquals(kbps, preset.bitrateKbps)
    }
}
