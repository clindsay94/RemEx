package com.clindsay94.remex.screenmirror

/** Sends one `RemexMessage` envelope up the phone's `/ws` session. False when it could not be sent. */
fun interface MirrorControlSender {
    fun send(json: String): Boolean
}

interface MirrorDevice {
    fun isLocked(): Boolean

    fun batteryPercent(): Int

    fun isCharging(): Boolean

    fun hasEncoder(): Boolean
}

/**
 * What the consent step shows. [skipRemExStep] means the owner asked from this phone, so the UI
 * goes straight to Android's dialog; [pickOneApp] selects `createConfigForUserChoice()`; [control]
 * means the PC asked for control and this phone can give it, so the share will let the PC act.
 */
data class MirrorConsentPrompt(
    val requestId: String,
    val pcName: String,
    val lowBattery: Boolean,
    val batteryPercent: Int,
    val skipRemExStep: Boolean,
    val pickOneApp: Boolean,
    val control: Boolean = false,
)

interface MirrorConsentPrompter {
    fun show(p: MirrorConsentPrompt)

    fun dismiss(requestId: String)

    /** The phone offered and the PC sent no request within 10 s (`screen_share_pc_no_answer`). */
    fun showPcDidNotAnswer()
}

/** The PC's caps from `phone_screen_request`; each value of 0 or less means "use the preset". */
data class MirrorLimits(
    val maxLongEdge: Int,
    val maxFps: Int,
    val maxBitrateKbps: Int,
)

interface MirrorCapture {
    fun start(sessionId: String, token: String, pickOneApp: Boolean, limits: MirrorLimits)

    fun stop()

    fun requestKeyframe()

    fun tune(fps: Int, bitrateKbps: Int)

    fun stepDown(to: MirrorPreset)

    /** What the next `phone_screen_meta` reports; a running share re-sends meta at once. */
    fun capabilitiesChanged(capabilities: MirrorCapabilities)
}

/** Build switch, `screen_pc_may_control` and the control service as they stand, for a capture of [scope]. */
fun interface MirrorControlStatus {
    fun capabilities(scope: CapturedScope): MirrorCapabilities
}

fun interface MirrorScheduler {
    fun after(ms: Long, block: () -> Unit): Cancel

    fun interface Cancel {
        fun cancel()
    }
}

interface MirrorSettings {
    fun pickOneApp(): Boolean
}
