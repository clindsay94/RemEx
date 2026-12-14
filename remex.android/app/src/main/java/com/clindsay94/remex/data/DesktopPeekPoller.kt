package com.clindsay94.remex.data

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import org.json.JSONObject

/** What the live peek shows (RemEx-xxz5f). [T] is the decoded picture; a `Bitmap` in the app. */
sealed interface DesktopPeekState<out T> {
    /** Nothing on screen asks for a peek, or this PC cannot answer one: the old placeholder stays. */
    data object Hidden : DesktopPeekState<Nothing>

    /** Asked, no answer yet. */
    data object Loading : DesktopPeekState<Nothing>

    data class Image<T>(val image: T) : DesktopPeekState<T>

    data object Locked : DesktopPeekState<Nothing>

    data object Unavailable : DesktopPeekState<Nothing>
}

/** The `state` of a `desktop_peek_response`, mirroring `DesktopPeekValidation` on the PC. */
enum class DesktopPeekReply(val wire: String) {
    Ok("ok"),
    Locked("locked"),
    Held("held"),
    Busy("busy"),
    Unavailable("unavailable");

    companion object {
        fun fromWire(value: String?): DesktopPeekReply? = entries.firstOrNull { it.wire == value }
    }
}

/** One parsed `desktop_peek_response` payload; [jpegBase64] is non-null only for [DesktopPeekReply.Ok]. */
data class DesktopPeekPayload(val reply: DesktopPeekReply, val jpegBase64: String?)

/**
 * The phone side of the live peek (RemEx-xxz5f; docs/API_CONTRACTS.md §12): when to ask the PC for a
 * picture and what the answer means for [state].
 *
 * A plain state machine so it is testable without a socket or a dispatcher: the caller feeds it
 * [setConditions], [onReply] and [tick], and sleeps for [msUntilNextTick] between ticks.
 *
 * Two inputs, because they end differently. Not ELIGIBLE (no authenticated connection, or a PC without
 * `supportsDesktopPeek`) hides the peek. Eligible but not WANTED (no peek lease, or the app in the
 * background) only pauses it: the picture stays put, so a page half-swiped away does not blink.
 *
 * One request is in flight at a time. The next goes [CADENCE_MS] after a reply, or [TIMEOUT_MS] after an
 * unanswered request: the PC answers a rate-limited or invalid request with nothing at all.
 */
class DesktopPeekPoller<T>(
    /** Queues one request; false when it could not be queued. */
    private val send: () -> Boolean,
    private val nowMs: () -> Long,
) {
    private val _state = MutableStateFlow<DesktopPeekState<T>>(DesktopPeekState.Hidden)
    val state: StateFlow<DesktopPeekState<T>> = _state.asStateFlow()

    /** The last picture for this connection, kept while the peek is hidden; cleared by [reset]. */
    private val _lastImage = MutableStateFlow<T?>(null)
    val lastImage: StateFlow<T?> = _lastImage.asStateFlow()

    private var eligible = false
    private var wanted = false
    private val running get() = eligible && wanted
    private var inFlightSinceMs: Long? = null
    private var nextSendAtMs = 0L

    @Synchronized
    fun setConditions(eligible: Boolean, wanted: Boolean) {
        this.eligible = eligible
        this.wanted = wanted
        if (!eligible) {
            inFlightSinceMs = null
            nextSendAtMs = 0L
            _state.value = DesktopPeekState.Hidden
            return
        }
        // A request still in flight from before a pause stays in flight: asking again at once could
        // land inside the PC's one-per-second gate and get no answer at all.
        if (running && _state.value is DesktopPeekState.Hidden) {
            _state.value = _lastImage.value?.let { DesktopPeekState.Image(it) } ?: DesktopPeekState.Loading
        }
    }

    /** Hides the peek and forgets the picture: a new connection may be a different PC. */
    @Synchronized
    fun reset() {
        setConditions(eligible = false, wanted = wanted)
        _lastImage.value = null
    }

    /** Sends when one is due. Call it again after [msUntilNextTick]. */
    @Synchronized
    fun tick() {
        if (!running) return
        val now = nowMs()
        val since = inFlightSinceMs
        if (since != null) {
            if (now - since < TIMEOUT_MS) return
            inFlightSinceMs = null
            nextSendAtMs = now
        }
        if (now < nextSendAtMs) return
        if (send()) {
            inFlightSinceMs = now
        } else {
            nextSendAtMs = now + TIMEOUT_MS
        }
    }

    /** How long the driver may sleep before the next [tick]; null while hidden or paused. */
    @Synchronized
    fun msUntilNextTick(): Long? {
        if (!running) return null
        val now = nowMs()
        val due = inFlightSinceMs?.let { it + TIMEOUT_MS } ?: nextSendAtMs
        return (due - now).coerceAtLeast(0L)
    }

    /**
     * One answer from the PC, with its picture already decoded ([image] is null for every state but
     * `ok`, or when the bytes did not decode). `busy` and `held` keep the last picture. Taken while
     * paused too, since it answers a request this connection made; ignored while hidden.
     */
    @Synchronized
    fun onReply(reply: DesktopPeekReply, image: T?) {
        if (!eligible) return
        inFlightSinceMs = null
        nextSendAtMs = nowMs() + CADENCE_MS
        _state.value =
            when (reply) {
                DesktopPeekReply.Ok ->
                    if (image != null) {
                        _lastImage.value = image
                        DesktopPeekState.Image(image)
                    } else {
                        DesktopPeekState.Unavailable
                    }
                DesktopPeekReply.Locked -> DesktopPeekState.Locked
                DesktopPeekReply.Unavailable -> DesktopPeekState.Unavailable
                DesktopPeekReply.Busy, DesktopPeekReply.Held ->
                    _lastImage.value?.let { DesktopPeekState.Image(it) } ?: DesktopPeekState.Unavailable
            }
    }

    companion object {
        /** Widest picture asked for; the PC accepts 160-480 (`DesktopPeekValidation`). */
        const val MAX_WIDTH_PX = 480
        const val CADENCE_MS = 2_000L
        const val TIMEOUT_MS = 4_000L

        /** The `host_info` flag a PC that answers peeks sets. Absent means an older PC. */
        const val CapabilityField = "supportsDesktopPeek"

        fun parseSupported(hostInfoJson: String?): Boolean {
            if (hostInfoJson.isNullOrBlank()) return false
            return runCatching { JSONObject(hostInfoJson).opt(CapabilityField) == true }.getOrDefault(false)
        }

        /** Null for anything that is not a peek answer this phone understands. Never throws. */
        fun parsePayload(json: String?): DesktopPeekPayload? {
            if (json.isNullOrBlank()) return null
            return runCatching {
                val obj = JSONObject(json)
                val reply = DesktopPeekReply.fromWire(obj.optString("state")) ?: return null
                val base64 =
                    if (reply == DesktopPeekReply.Ok && obj.has("jpegBase64") && !obj.isNull("jpegBase64")) {
                        obj.optString("jpegBase64").ifBlank { null }
                    } else {
                        null
                    }
                DesktopPeekPayload(reply, base64)
            }.getOrNull()
        }
    }
}
