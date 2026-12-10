package com.clindsay94.remex.screenmirror

/**
 * Caps the frame rate of a surface-input encoder without restarting it (plan B-T4): after each
 * encoded frame the encoder is suspended (`PARAMETER_KEY_SUSPEND`) until one capped interval has
 * passed. No IDR and no restart, so lifting the cap is one resume on the next tick.
 */
class FpsGate(private val fullFps: Int) {
    enum class GateAction { NONE, SUSPEND, RESUME }

    private var cap = fullFps
    private var suspended = false
    private var resumeAtMs = 0L

    /** [fps] of 0 or less, or at or above the full rate, removes the cap. */
    fun setCap(fps: Int) {
        cap = if (fps <= 0) fullFps else minOf(fps, fullFps)
    }

    fun onFrameEncoded(nowMs: Long): GateAction {
        if (cap >= fullFps || suspended) return GateAction.NONE
        suspended = true
        resumeAtMs = nowMs + 1_000L / cap
        return GateAction.SUSPEND
    }

    fun onTick(nowMs: Long): GateAction {
        if (!suspended) return GateAction.NONE
        if (cap >= fullFps || nowMs >= resumeAtMs) {
            suspended = false
            return GateAction.RESUME
        }
        return GateAction.NONE
    }
}
