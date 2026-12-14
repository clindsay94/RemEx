package com.clindsay94.remex.screenmirror

import android.media.MediaCodecInfo
import android.media.MediaFormat
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class EncoderFormatSpecTest {
    private val config = MirrorStreamConfig(width = 720, height = 1280, fps = 30, bitrateKbps = 4000, preset = MirrorPreset.BALANCED)

    @Test
    fun iFrameInterval2_noBFrames_surfaceColor() {
        val spec = encoderFormatSpec(config)

        // The MediaFormat constants are compile-time strings, so this also pins the literal keys.
        assertEquals("video/avc", spec[MediaFormat.KEY_MIME])
        assertEquals(2, spec[MediaFormat.KEY_I_FRAME_INTERVAL])
        assertEquals(0, spec[MediaFormat.KEY_MAX_B_FRAMES])
        assertEquals(MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface, spec[MediaFormat.KEY_COLOR_FORMAT])
    }

    @Test
    fun tunedBitrateCap_survivesANewCodec_butNeverRaisesTheConfig() {
        assertEquals(4_000_000, encoderFormatSpec(config, bitrateCapKbps = 0)[MediaFormat.KEY_BIT_RATE])
        assertEquals(1_500_000, encoderFormatSpec(config, bitrateCapKbps = 1500)[MediaFormat.KEY_BIT_RATE])
        assertEquals(4_000_000, encoderFormatSpec(config, bitrateCapKbps = 9000)[MediaFormat.KEY_BIT_RATE])
    }

    @Test
    fun sizeRateAndLatency_comeFromTheConfig() {
        val spec = encoderFormatSpec(config)

        assertEquals(720, spec[MediaFormat.KEY_WIDTH])
        assertEquals(1280, spec[MediaFormat.KEY_HEIGHT])
        assertEquals(30, spec[MediaFormat.KEY_FRAME_RATE])
        assertEquals(4_000_000, spec[MediaFormat.KEY_BIT_RATE])
        assertEquals(MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_VBR, spec[MediaFormat.KEY_BITRATE_MODE])
        assertEquals(0, spec[MediaFormat.KEY_LATENCY])
        assertEquals(0, spec[MediaFormat.KEY_PRIORITY])
        assertEquals(1, spec[MediaFormat.KEY_PREPEND_HEADER_TO_SYNC_FRAMES])
        assertTrue((spec[MediaFormat.KEY_REPEAT_PREVIOUS_FRAME_AFTER] as Long) > 0)
    }
}
