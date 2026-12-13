package com.clindsay94.remex.screenmirror

import kotlinx.coroutines.delay
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

/** Why the phone dropped a `phone_screen_input`. Nothing is sent back; the PC learns the state from meta. */
enum class ControlRefusal {
    BUILD_OFF,
    SWITCH_OFF,
    SERVICE_OFF,
    LOCKED,
    APP_SCOPE,
    WRONG_SESSION,
    NOT_OFFERED,
    STALE_SERIAL,
    REPLAYED_SEQ,
    UNMAPPABLE,
}

/** The live mirror session an input must belong to; [streamSerial] is the serial of the latest meta sent. */
data class ControlSession(val sessionId: String, val scope: CapturedScope, val streamSerial: Long)

/** What [ControlGate] reads and drives on the device. */
interface ControlPorts {
    /** `screen_pc_may_control`, read fresh from DataStore on every call. */
    suspend fun pcMayControl(): Boolean

    /** What the phone reports to the PC for [sessionId] right now; NONE once that share has stopped or been replaced. */
    fun reported(sessionId: String): MirrorCapabilities

    fun isLocked(): Boolean

    fun serviceConnected(): Boolean

    /** True while a text field has an input connection the service can commit to. */
    fun typingReady(): Boolean

    fun displaySize(): Pair<Int, Int>

    /**
     * Returns only once the command has finished on screen, so the next one cannot cancel it. A [ControlCommand.Touch]
     * is the exception: it is handed to the held touch at once, which paces itself.
     */
    suspend fun perform(command: ControlCommand): Boolean

    /** Lifts the PC's held touch where it is; nothing when none is held. */
    suspend fun releaseTouch()
}

/**
 * What the phone reports in `phone_screen_response` and `phone_screen_meta`. Typing follows control because
 * minSdk 34 always has the accessibility input-method API.
 */
fun mirrorCapabilities(
    buildEnabled: Boolean,
    pcMayControl: Boolean,
    serviceConnected: Boolean,
    scope: CapturedScope,
): MirrorCapabilities {
    val control = buildEnabled && pcMayControl && serviceConnected && scope == CapturedScope.SCREEN
    return MirrorCapabilities(control = control, typing = control)
}

internal const val TYPING_HOLD_MS = 1_500L
private const val TYPING_POLL_MS = 50L

private val TOUCH_LIFTING_REFUSALS =
    setOf(
        ControlRefusal.SWITCH_OFF,
        ControlRefusal.SERVICE_OFF,
        ControlRefusal.LOCKED,
        ControlRefusal.APP_SCOPE,
        ControlRefusal.NOT_OFFERED,
        ControlRefusal.STALE_SERIAL,
    )

/**
 * The phone's trust boundary for PC control: every input is checked against the build switch, the user's
 * switch, the service, the keyguard and the session before anything is performed, one at a time.
 */
class ControlGate(
    private val buildEnabled: Boolean,
    private val ports: ControlPorts,
    private val clock: () -> Long,
) {
    private val serial = Mutex()
    private var seqSessionId: String? = null
    private var lastSeq = 0L

    // Set by a hold that timed out, so a run of keystrokes with no field focused costs one hold, not one each.
    private var typingGaveUp = false

    /** Null when the input was handed to the service; otherwise why it was dropped. */
    suspend fun onInput(input: PhoneScreenInbound.Input, session: ControlSession?): ControlRefusal? =
        serial.withLock {
            val refusal = admitAndPerform(input, session)
            // A finger the PC may no longer move must not stay down until the watchdog lifts it.
            if (input.kind == InputKind.TOUCH && refusal in TOUCH_LIFTING_REFUSALS) ports.releaseTouch()
            refusal
        }

    private suspend fun admitAndPerform(input: PhoneScreenInbound.Input, session: ControlSession?): ControlRefusal? {
        if (!buildEnabled) return ControlRefusal.BUILD_OFF
        if (session == null || input.sessionId != session.sessionId) return ControlRefusal.WRONG_SESSION
        if (seqSessionId != session.sessionId) {
            seqSessionId = session.sessionId
            lastSeq = 0L
            typingGaveUp = false
        }
        if (input.seq <= lastSeq) return ControlRefusal.REPLAYED_SEQ
        lastSeq = input.seq
        if (input.streamSerial != session.streamSerial) return ControlRefusal.STALE_SERIAL
        if (session.scope != CapturedScope.SCREEN) return ControlRefusal.APP_SCOPE
        liveRefusal()?.let { return it }

        val (w, h) = ports.displaySize()
        val command = mapControlInput(input, w, h) ?: return ControlRefusal.UNMAPPABLE
        val typing = command is ControlCommand.Key || command is ControlCommand.Text
        // The PC may only drive what the phone told it it could, whatever the switch says.
        if (!offered(session, typing)) return ControlRefusal.NOT_OFFERED
        if (typing) {
            if (!awaitTyping()) return ControlRefusal.UNMAPPABLE
            // The hold can outlast the switch, the service, the screen staying unlocked or the share itself.
            liveRefusal()?.let { return it }
            if (!offered(session, typing = true)) return ControlRefusal.NOT_OFFERED
        } else {
            // A tap or a global action may focus a field, so the next text gets a full hold again.
            typingGaveUp = false
        }
        ports.perform(command)
        return null
    }

    private fun offered(session: ControlSession, typing: Boolean): Boolean {
        val reported = ports.reported(session.sessionId)
        return reported.control && (!typing || reported.typing)
    }

    private suspend fun liveRefusal(): ControlRefusal? =
        when {
            !ports.pcMayControl() -> ControlRefusal.SWITCH_OFF
            !ports.serviceConnected() -> ControlRefusal.SERVICE_OFF
            ports.isLocked() -> ControlRefusal.LOCKED
            else -> null
        }

    // Clicking a field and typing at once sends text before the field's input connection has started.
    private suspend fun awaitTyping(): Boolean {
        if (ports.typingReady()) {
            typingGaveUp = false
            return true
        }
        if (typingGaveUp) return false
        val deadline = clock() + TYPING_HOLD_MS
        while (!ports.typingReady()) {
            val left = deadline - clock()
            if (left <= 0) {
                typingGaveUp = true
                return false
            }
            delay(minOf(TYPING_POLL_MS, left))
        }
        return true
    }
}

/**
 * Merges runs of neighbouring scrolls at the same point into one, so a wheel burst becomes one swipe instead of
 * swipes that each cancel the one before. The merged scroll keeps the last seq; one that sums to nothing is dropped.
 */
fun coalesceScrolls(pending: List<PhoneScreenInbound.Input>): List<PhoneScreenInbound.Input> {
    val out = ArrayList<PhoneScreenInbound.Input>(pending.size)
    for (next in pending) {
        val last = out.lastOrNull()
        if (last != null && next.kind == InputKind.SCROLL && last.kind == InputKind.SCROLL &&
            last.sessionId == next.sessionId && last.streamSerial == next.streamSerial &&
            last.x == next.x && last.y == next.y
        ) {
            out[out.lastIndex] = next.copy(dy = ((last.dy ?: 0f) + (next.dy ?: 0f)).coerceIn(-SCROLL_DY_MAX, SCROLL_DY_MAX))
        } else {
            out += next
        }
    }
    return out.filterNot { it.kind == InputKind.SCROLL && it.dy == 0f }
}

private const val SCROLL_DY_MAX = 10f
