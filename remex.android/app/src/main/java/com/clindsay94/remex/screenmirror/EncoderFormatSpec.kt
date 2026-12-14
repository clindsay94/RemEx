package com.clindsay94.remex.screenmirror

// MediaFormat / MediaCodecInfo values as literals so this package stays pure; EncoderFormatSpecTest
// compares each against the real constant.
private const val KEY_MIME = "mime"
private const val KEY_WIDTH = "width"
private const val KEY_HEIGHT = "height"
private const val KEY_BIT_RATE = "bitrate"
private const val KEY_BITRATE_MODE = "bitrate-mode"
private const val KEY_FRAME_RATE = "frame-rate"
private const val KEY_COLOR_FORMAT = "color-format"
private const val KEY_I_FRAME_INTERVAL = "i-frame-interval"
private const val KEY_MAX_B_FRAMES = "max-bframes"
private const val KEY_LATENCY = "latency"
private const val KEY_PRIORITY = "priority"
private const val KEY_REPEAT_PREVIOUS_FRAME_AFTER = "repeat-previous-frame-after"
private const val KEY_PREPEND_HEADER_TO_SYNC_FRAMES = "prepend-sps-pps-to-idr-frames"

const val MIRROR_MIME_AVC = "video/avc"
private const val COLOR_FORMAT_SURFACE = 0x7F000789
private const val BITRATE_MODE_VBR = 1
private const val PRIORITY_REALTIME = 0

/** A static screen still sends a frame this often (µs), so the PC never sits on a stale picture. */
private const val REPEAT_PREVIOUS_FRAME_AFTER_US = 250_000L

/** A `phone_screen_tune` bitrate cap (0 or less means none) never raises the config's own. */
fun effectiveBitrateKbps(c: MirrorStreamConfig, capKbps: Int): Int = if (capKbps <= 0) c.bitrateKbps else minOf(capKbps, c.bitrateKbps)

/**
 * The `MediaFormat` for the screen mirror encoder (spec §5): surface input, VBR, an IDR every 2 s,
 * no B-frames, lowest latency, realtime priority, SPS/PPS on every sync frame.
 */
fun encoderFormatSpec(c: MirrorStreamConfig, bitrateCapKbps: Int = 0): Map<String, Any> =
    linkedMapOf(
        KEY_MIME to MIRROR_MIME_AVC,
        KEY_WIDTH to c.width,
        KEY_HEIGHT to c.height,
        KEY_BIT_RATE to effectiveBitrateKbps(c, bitrateCapKbps) * 1000,
        KEY_BITRATE_MODE to BITRATE_MODE_VBR,
        KEY_FRAME_RATE to c.fps,
        KEY_COLOR_FORMAT to COLOR_FORMAT_SURFACE,
        KEY_I_FRAME_INTERVAL to 2,
        KEY_MAX_B_FRAMES to 0,
        KEY_LATENCY to 0,
        KEY_PRIORITY to PRIORITY_REALTIME,
        KEY_REPEAT_PREVIOUS_FRAME_AFTER to REPEAT_PREVIOUS_FRAME_AFTER_US,
        KEY_PREPEND_HEADER_TO_SYNC_FRAMES to 1,
    )
