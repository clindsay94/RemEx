package com.clindsay94.remex.service

import android.hardware.display.DisplayManager
import android.hardware.display.VirtualDisplay
import android.media.MediaCodec
import android.media.MediaCodecList
import android.media.MediaFormat
import android.media.projection.MediaProjection
import android.os.Bundle
import android.os.Handler
import android.os.SystemClock
import android.util.Log
import android.view.Surface
import com.clindsay94.remex.screenmirror.FpsGate
import com.clindsay94.remex.screenmirror.MIRROR_MIME_AVC
import com.clindsay94.remex.screenmirror.MirrorStreamConfig
import com.clindsay94.remex.screenmirror.effectiveBitrateKbps
import com.clindsay94.remex.screenmirror.encoderFormatSpec
import com.clindsay94.remex.ui.screens.hasNalType
import com.clindsay94.remex.ui.screens.scanNalTypes

/** The PC's per-frame payload cap (`PhoneFrameEnvelope.MaxPayloadBytes`, remex.core). */
internal const val MAX_ACCESS_UNIT_BYTES = 4 * 1024 * 1024

private const val NAL_SPS = 7

/**
 * The access unit to put in an RPXF envelope, or null when it must be dropped (over the PC's cap,
 * which would end the session there). A keyframe without an SPS gets the cached codec config in
 * front, for encoders that ignore `KEY_PREPEND_HEADER_TO_SYNC_FRAMES`.
 */
internal fun prepareAccessUnit(au: ByteArray, keyFrame: Boolean, codecConfig: ByteArray?): ByteArray? {
    val prepared =
        if (keyFrame && codecConfig != null && !scanNalTypes(au, 0, au.size, 1 shl NAL_SPS).hasNalType(NAL_SPS)) {
            codecConfig + au
        } else {
            au
        }
    return prepared.takeIf { it.size <= MAX_ACCESS_UNIT_BYTES }
}

internal data class AvcEncoderChoice(val name: String, val software: Boolean)

/** A hardware H.264 encoder if there is one, else Android's software one (spec §5), else null. */
internal fun pickAvcEncoder(): AvcEncoderChoice? {
    val encoders =
        MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos.filter { info ->
            info.isEncoder && info.supportedTypes.any { it.equals(MIRROR_MIME_AVC, ignoreCase = true) }
        }
    encoders.firstOrNull { it.isHardwareAccelerated && !it.isAlias }?.let { return AvcEncoderChoice(it.name, false) }
    val software = encoders.firstOrNull { it.name == SOFTWARE_AVC_ENCODER } ?: encoders.firstOrNull { !it.isAlias }
    return software?.let { AvcEncoderChoice(it.name, true) }
}

private const val SOFTWARE_AVC_ENCODER = "c2.android.avc.encoder"

/**
 * MediaCodec H.264 over one VirtualDisplay (plan B-T4). Every call is marshalled onto [handler]'s
 * thread, where the codec's callbacks also run, so nothing here needs a lock.
 *
 * One VirtualDisplay for the whole session: Android 14 refuses a second `createVirtualDisplay` on the
 * same MediaProjection, so [reconfigure] resizes it and swaps its surface to a new codec instead.
 */
internal class ScreenMirrorEncoder(
    private val projection: MediaProjection,
    private val choice: AvcEncoderChoice,
    private val densityDpi: Int,
    private val handler: Handler,
    /** A prepared access unit; [sequence] counts every encoded unit, so a drop shows as a gap. */
    private val onAccessUnit: (au: ByteArray, keyFrame: Boolean, sequence: Long) -> Unit,
    private val onFailure: (Throwable) -> Unit,
) {
    val encoderName: String get() = choice.name

    private var display: VirtualDisplay? = null
    private var codec: MediaCodec? = null
    private var inputSurface: Surface? = null
    private var config: MirrorStreamConfig? = null
    private var codecConfig: ByteArray? = null
    private var sequence = 0L
    private var gate = FpsGate(30)
    private var fpsCap = 0
    private var bitrateCapKbps = 0
    private var paused = false
    private var gateHolding = false
    private var released = false

    private val tick =
        object : Runnable {
            override fun run() {
                if (released || !gateHolding) return
                if (gate.onTick(SystemClock.elapsedRealtime()) == FpsGate.GateAction.RESUME) {
                    gateHolding = false
                    if (!paused) setSuspended(false)
                } else {
                    handler.postDelayed(this, TICK_MS)
                }
            }
        }

    fun start(c: MirrorStreamConfig) = post { open(c) }

    /** Rotation, step-down and resize all land here: new codec at the new size, starting on an IDR. */
    fun reconfigure(c: MirrorStreamConfig) =
        post {
            closeCodec()
            open(c)
        }

    fun requestKeyframe() = post { codec?.setParameters(Bundle().apply { putInt(MediaCodec.PARAMETER_KEY_REQUEST_SYNC_FRAME, 0) }) }

    /** `phone_screen_tune`: values of 0 or less restore the config's own. Never above the config. */
    fun tune(fps: Int, bitrateKbps: Int) =
        post {
            val c = config ?: return@post
            val kbps = effectiveBitrateKbps(c, bitrateKbps)
            codec?.setParameters(Bundle().apply { putInt(MediaCodec.PARAMETER_KEY_VIDEO_BITRATE, kbps * 1000) })
            fpsCap = fps
            bitrateCapKbps = bitrateKbps
            gate.setCap(fps)
            handler.removeCallbacks(tick)
            tick.run()
        }

    /** Captured content hidden (`onCapturedContentVisibilityChanged(false)`): send nothing until shown. */
    fun setPaused(value: Boolean) =
        post {
            paused = value
            setSuspended(value || gateHolding)
        }

    fun release() =
        post {
            released = true
            handler.removeCallbacks(tick)
            closeCodec()
            try {
                display?.release()
            } catch (e: Exception) {
                Log.w(TAG, "VirtualDisplay release failed", e)
            }
            display = null
        }

    private fun open(c: MirrorStreamConfig) {
        if (released) return
        try {
            val format = MediaFormat.createVideoFormat(MIRROR_MIME_AVC, c.width, c.height)
            for ((key, value) in encoderFormatSpec(c, bitrateCapKbps)) {
                when (value) {
                    is Int -> format.setInteger(key, value)
                    is Long -> format.setLong(key, value)
                    is String -> format.setString(key, value)
                    is Float -> format.setFloat(key, value)
                }
            }
            val next = MediaCodec.createByCodecName(choice.name)
            next.setCallback(Callback(next), handler)
            next.configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
            val surface = next.createInputSurface()
            next.start()
            codec = next
            inputSurface = surface
            config = c
            codecConfig = null
            gate = FpsGate(c.fps).also { it.setCap(fpsCap) }
            gateHolding = false

            val current = display
            if (current == null) {
                display =
                    projection.createVirtualDisplay(
                        "RemEx screen share",
                        c.width,
                        c.height,
                        densityDpi,
                        DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR,
                        surface,
                        null,
                        handler,
                    )
            } else {
                current.resize(c.width, c.height, densityDpi)
                current.surface = surface
            }
            if (paused) setSuspended(true)
        } catch (e: Exception) {
            Log.e(TAG, "Encoder start failed (${choice.name}, ${c.width}x${c.height})", e)
            closeCodec()
            onFailure(e)
        }
    }

    private fun closeCodec() {
        handler.removeCallbacks(tick)
        display?.surface = null
        val old = codec
        codec = null
        try {
            old?.stop()
        } catch (e: Exception) {
            // Already stopped or in error; release below still frees it.
        }
        try {
            old?.release()
        } catch (e: Exception) {
            Log.w(TAG, "Codec release failed", e)
        }
        inputSurface?.release()
        inputSurface = null
    }

    private fun setSuspended(value: Boolean) {
        codec?.setParameters(Bundle().apply { putInt(MediaCodec.PARAMETER_KEY_SUSPEND, if (value) 1 else 0) })
    }

    private fun post(block: () -> Unit) {
        handler.post {
            try {
                block()
            } catch (e: Exception) {
                Log.e(TAG, "Encoder operation failed", e)
                onFailure(e)
            }
        }
    }

    private inner class Callback(private val owner: MediaCodec) : MediaCodec.Callback() {
        override fun onInputBufferAvailable(codec: MediaCodec, index: Int) {
            // Surface input: never called with a buffer to fill.
        }

        override fun onOutputBufferAvailable(codec: MediaCodec, index: Int, info: MediaCodec.BufferInfo) {
            if (owner !== this@ScreenMirrorEncoder.codec) return
            try {
                val buffer = codec.getOutputBuffer(index)
                if (buffer != null && info.size > 0) {
                    buffer.position(info.offset)
                    buffer.limit(info.offset + info.size)
                    val bytes = ByteArray(info.size).also { buffer.get(it) }
                    if (info.flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG != 0) {
                        codecConfig = bytes
                    } else {
                        onEncoded(bytes, info.flags and MediaCodec.BUFFER_FLAG_KEY_FRAME != 0)
                    }
                }
            } finally {
                codec.releaseOutputBuffer(index, false)
            }
        }

        override fun onError(codec: MediaCodec, e: MediaCodec.CodecException) {
            if (owner !== this@ScreenMirrorEncoder.codec) return
            Log.e(TAG, "Encoder error (${choice.name})", e)
            onFailure(e)
        }

        override fun onOutputFormatChanged(codec: MediaCodec, format: MediaFormat) = Unit
    }

    private fun onEncoded(au: ByteArray, keyFrame: Boolean) {
        sequence++
        val prepared = prepareAccessUnit(au, keyFrame, codecConfig)
        if (prepared == null) {
            Log.w(TAG, "Dropping a ${au.size}-byte access unit over the PC's cap; asking for a keyframe")
            codec?.setParameters(Bundle().apply { putInt(MediaCodec.PARAMETER_KEY_REQUEST_SYNC_FRAME, 0) })
        } else {
            onAccessUnit(prepared, keyFrame, sequence)
        }
        if (gate.onFrameEncoded(SystemClock.elapsedRealtime()) == FpsGate.GateAction.SUSPEND) {
            gateHolding = true
            setSuspended(true)
            handler.postDelayed(tick, TICK_MS)
        }
    }

    private companion object {
        const val TAG = "ScreenMirrorEncoder"
        const val TICK_MS = 20L
    }
}
