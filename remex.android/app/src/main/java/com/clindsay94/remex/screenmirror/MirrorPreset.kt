package com.clindsay94.remex.screenmirror

import kotlin.math.roundToInt

/** Picture quality presets (spec §5): long edge in pixels, frames per second, bitrate. */
enum class MirrorPreset(val longEdge: Int, val fps: Int, val bitrateKbps: Int) {
    SHARP(1920, 60, 8000),
    BALANCED(1280, 30, 4000),
    BATTERY(960, 15, 2000),
    ;

    fun stepDown(): MirrorPreset? =
        when (this) {
            SHARP -> BALANCED
            BALANCED -> BATTERY
            BATTERY -> null
        }
}

data class MirrorStreamConfig(
    val width: Int,
    val height: Int,
    val fps: Int,
    val bitrateKbps: Int,
    val preset: MirrorPreset,
)

private const val ALIGN = 16

/**
 * Per field, the lower of the phone's preset and the PC's request; a request value of 0 or less
 * means "use the preset". The output keeps the display's orientation and aspect and never exceeds
 * the display. The software encoder gets half the bitrate (spec §5).
 */
fun mirrorStreamConfig(
    displayW: Int,
    displayH: Int,
    phoneDefault: MirrorPreset,
    maxLongEdge: Int,
    maxFps: Int,
    maxBitrateKbps: Int,
    softwareEncoder: Boolean,
): MirrorStreamConfig {
    val displayLong = maxOf(displayW, displayH).coerceAtLeast(ALIGN)
    val displayShort = minOf(displayW, displayH).coerceAtLeast(ALIGN)

    val longCap = lowerOf(phoneDefault.longEdge, maxLongEdge)
    val long = floorToAlign(minOf(longCap, displayLong))

    val scaledShort = displayShort.toDouble() * long / displayLong
    var short = (scaledShort / ALIGN).roundToInt() * ALIGN
    // Rounding to the nearest can step past the display's own short edge; that would be an upscale.
    if (short > displayShort) short = floorToAlign(displayShort)
    short = short.coerceAtLeast(ALIGN)

    val fps = lowerOf(phoneDefault.fps, maxFps)
    val requestedKbps = lowerOf(phoneDefault.bitrateKbps, maxBitrateKbps)
    val bitrate = if (softwareEncoder) requestedKbps / 2 else requestedKbps

    val landscape = displayW >= displayH
    return MirrorStreamConfig(
        width = if (landscape) long else short,
        height = if (landscape) short else long,
        fps = fps,
        bitrateKbps = bitrate,
        preset = phoneDefault,
    )
}

private fun lowerOf(preset: Int, requested: Int): Int = if (requested <= 0) preset else minOf(preset, requested)

private fun floorToAlign(value: Int): Int = ((value / ALIGN) * ALIGN).coerceAtLeast(ALIGN)
