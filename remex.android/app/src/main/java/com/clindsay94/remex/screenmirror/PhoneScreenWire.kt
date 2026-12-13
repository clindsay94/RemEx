package com.clindsay94.remex.screenmirror

import kotlin.math.abs
import org.json.JSONObject

/** One decoded PC -> phone `phone_screen_*` envelope, from `/ws` or `/ws/phone-screen` (spec §3.3). */
sealed interface PhoneScreenInbound {
    data class Request(
        val requestId: String,
        val inReplyTo: String?,
        val streamToken: String,
        val pcName: String,
        val wantsControl: Boolean,
        val maxFps: Int,
        val maxLongEdge: Int,
        val bitrateKbps: Int,
    ) : PhoneScreenInbound

    data class Stop(val sessionId: String) : PhoneScreenInbound

    data class Keyframe(val sessionId: String) : PhoneScreenInbound

    data class Tune(val sessionId: String, val fps: Int, val bitrateKbps: Int) : PhoneScreenInbound

    /**
     * One validated `phone_screen_input`. Coordinates are 0..1 of the meta size, `keyName` is one the kind
     * accepts and `text` is already CRLF-normalised; durations are clamped later by [mapControlInput].
     */
    data class Input(
        val sessionId: String,
        val seq: Long,
        val streamSerial: Long,
        val kind: InputKind,
        val x: Float?,
        val y: Float?,
        val x2: Float?,
        val y2: Float?,
        val durationMs: Int?,
        val dy: Float?,
        val scale: Float?,
        val keyName: String?,
        val meta: Int,
        val text: String?,
        val phase: TouchPhase? = null,
    ) : PhoneScreenInbound

    /** Unreadable, unknown, or phone -> PC by mistake. Dropped by the consumer, never thrown. */
    data class Ignored(val type: String?) : PhoneScreenInbound
}

/** What the phone captured; the contract says `app` whenever Android's app picker was offered. */
enum class CapturedScope(val wire: String) {
    SCREEN("screen"),
    APP("app"),
    ;

    companion object {
        fun of(appPickerOffered: Boolean): CapturedScope = if (appPickerOffered) APP else SCREEN
    }
}

/** `phone_screen_input` kinds, with the fields each one must and may carry; any other field refuses the input. */
enum class InputKind(val wire: String, internal val required: Set<String>, internal val optional: Set<String> = emptySet()) {
    TAP("tap", setOf("x", "y")),
    LONG_PRESS("longPress", setOf("x", "y"), setOf("durationMs")),
    SWIPE("swipe", setOf("x", "y", "x2", "y2", "durationMs")),
    SCROLL("scroll", setOf("x", "y", "dy")),
    PINCH("pinch", setOf("x", "y", "scale"), setOf("durationMs")),
    GLOBAL("global", setOf("keyName")),
    KEY("key", setOf("keyName", "meta")),
    TEXT("text", setOf("text")),
    TOUCH("touch", setOf("phase", "x", "y")),
    ;

    companion object {
        fun fromWire(wire: String?): InputKind? = entries.firstOrNull { it.wire == wire }
    }
}

/** What the PC may do this session, as reported in `phone_screen_response` and `phone_screen_meta`. */
data class MirrorCapabilities(val control: Boolean, val typing: Boolean) {
    companion object {
        val NONE = MirrorCapabilities(control = false, typing = false)
    }
}

/** `reason` values of `phone_screen_response` (spec §3.3, plus `expired` from the contract). */
object PhoneScreenReasons {
    const val DECLINED = "declined"
    const val BUSY = "busy"
    const val UNSUPPORTED = "unsupported"
    const val LOCKED = "locked"
    const val BATTERY = "battery"
    const val THERMAL = "thermal"
    const val EXPIRED = "expired"
}

object PhoneScreenWire {
    const val PROTOCOL_VERSION = 2
    const val PC_NAME_MAX = 40
    private const val ID_MAX = 128

    const val REQUEST = "phone_screen_request"
    const val STOP = "phone_screen_stop"
    const val OFFER = "phone_screen_offer"
    const val RESPONSE = "phone_screen_response"
    const val STATE = "phone_screen_state"
    const val META = "phone_screen_meta"
    const val KEYFRAME = "phone_screen_keyframe"
    const val TUNE = "phone_screen_tune"
    const val INPUT = "phone_screen_input"
    const val TEXT_MAX = 4096

    fun offerJson(offerId: String): String = envelope(OFFER, "phoneScreenOffer", JSONObject().put("offerId", offerId))

    /** `apps` and `copy` are not offered in this phase, so they stay false. */
    fun responseJson(
        requestId: String,
        accepted: Boolean,
        reason: String?,
        capabilities: MirrorCapabilities = MirrorCapabilities.NONE,
    ): String {
        val caps =
            JSONObject()
                .put("control", capabilities.control)
                .put("typing", capabilities.typing)
                .put("apps", false)
                .put("copy", false)
        val body =
            JSONObject()
                .put("requestId", requestId)
                .put("accepted", accepted)
                .put("reason", reason ?: JSONObject.NULL)
                .put("capabilities", caps)
        return envelope(RESPONSE, "phoneScreenResponse", body)
    }

    fun stateJson(sessionId: String, started: Boolean, reason: String?): String {
        val body =
            JSONObject()
                .put("sessionId", sessionId)
                .put("state", if (started) "started" else "stopped")
                .put("reason", reason ?: JSONObject.NULL)
        return envelope(STATE, "phoneScreenState", body)
    }

    fun metaJson(
        sessionId: String,
        streamSerial: Long,
        width: Int,
        height: Int,
        rotation: Int,
        fps: Int,
        bitrateKbps: Int,
        encoderName: String,
        capturedScope: CapturedScope,
        capabilities: MirrorCapabilities = MirrorCapabilities.NONE,
    ): String {
        val body =
            JSONObject()
                .put("sessionId", sessionId)
                .put("streamSerial", streamSerial)
                .put("width", width)
                .put("height", height)
                .put("rotation", rotation)
                .put("fps", fps)
                .put("bitrateKbps", bitrateKbps)
                .put("encoderName", encoderName)
                .put("capturedScope", capturedScope.wire)
                .put(
                    "capabilities",
                    JSONObject().put("control", capabilities.control).put("typing", capabilities.typing),
                )
        return envelope(META, "phoneScreenMeta", body)
    }

    private fun envelope(type: String, slot: String, body: JSONObject): String =
        JSONObject()
            .put("type", type)
            .put("protocolVersion", PROTOCOL_VERSION)
            .put(slot, body)
            .toString()

    internal fun readId(body: JSONObject, key: String): String? {
        val value = body.opt(key) as? String ?: return null
        return value.takeIf { it.isNotBlank() && it.length <= ID_MAX }
    }

    internal fun readInt(body: JSONObject, key: String): Int = (body.opt(key) as? Number)?.toInt() ?: 0
}

/**
 * Never throws: it runs under the callback that delivers PC messages, which has nothing above it
 * to catch an exception (the `RoutineInbound.parse` rule).
 */
fun parsePhoneScreen(json: String?): PhoneScreenInbound {
    if (json == null) return PhoneScreenInbound.Ignored(null)
    val envelope = runCatching { JSONObject(json) }.getOrNull() ?: return PhoneScreenInbound.Ignored(null)
    val type = envelope.opt("type") as? String ?: return PhoneScreenInbound.Ignored(null)
    val parsed =
        runCatching {
            when (type) {
                PhoneScreenWire.REQUEST -> readRequest(envelope.optJSONObject("phoneScreenRequest"))
                PhoneScreenWire.STOP ->
                    envelope.optJSONObject("phoneScreenStop")
                        ?.let { PhoneScreenWire.readId(it, "sessionId") }
                        ?.let { PhoneScreenInbound.Stop(it) }
                PhoneScreenWire.KEYFRAME ->
                    envelope.optJSONObject("phoneScreenKeyframe")
                        ?.let { PhoneScreenWire.readId(it, "sessionId") }
                        ?.let { PhoneScreenInbound.Keyframe(it) }
                PhoneScreenWire.TUNE -> readTune(envelope.optJSONObject("phoneScreenTune"))
                PhoneScreenWire.INPUT -> readInput(envelope.optJSONObject("phoneScreenInput"))
                else -> null
            }
        }.getOrNull()
    return parsed ?: PhoneScreenInbound.Ignored(type)
}

private fun readRequest(body: JSONObject?): PhoneScreenInbound.Request? {
    if (body == null) return null
    val requestId = PhoneScreenWire.readId(body, "requestId") ?: return null
    val streamToken = PhoneScreenWire.readId(body, "streamToken") ?: return null
    return PhoneScreenInbound.Request(
        requestId = requestId,
        inReplyTo = PhoneScreenWire.readId(body, "inReplyTo"),
        streamToken = streamToken,
        pcName = sanitizePcName(body.opt("pcName") as? String ?: ""),
        wantsControl = body.opt("wantsControl") as? Boolean ?: false,
        maxFps = PhoneScreenWire.readInt(body, "maxFps"),
        maxLongEdge = PhoneScreenWire.readInt(body, "maxLongEdge"),
        bitrateKbps = PhoneScreenWire.readInt(body, "bitrateKbps"),
    )
}

private fun readTune(body: JSONObject?): PhoneScreenInbound.Tune? {
    if (body == null) return null
    val sessionId = PhoneScreenWire.readId(body, "sessionId") ?: return null
    return PhoneScreenInbound.Tune(
        sessionId = sessionId,
        fps = PhoneScreenWire.readInt(body, "fps"),
        bitrateKbps = PhoneScreenWire.readInt(body, "bitrateKbps"),
    )
}

private val INPUT_ENVELOPE_FIELDS = setOf("sessionId", "seq", "streamSerial", "kind")

/** The phone is the trust boundary: anything outside the contract's per-kind table refuses the whole input. */
private fun readInput(body: JSONObject?): PhoneScreenInbound.Input? {
    if (body == null) return null
    val kind = InputKind.fromWire(body.opt("kind") as? String) ?: return null
    // An explicit null counts as omitted.
    val present = body.keys().asSequence().filterNot { body.isNull(it) }.toSet() - INPUT_ENVELOPE_FIELDS
    if (!kind.required.all { it in present }) return null
    if (!present.all { it in kind.required || it in kind.optional }) return null

    val sessionId = PhoneScreenWire.readId(body, "sessionId") ?: return null
    val seq = readWholeLong(body.opt("seq"))?.takeIf { it >= 1 } ?: return null
    val streamSerial = readWholeLong(body.opt("streamSerial"))?.takeIf { it >= 0 } ?: return null

    val x = if ("x" in present) readUnit(body.opt("x")) ?: return null else null
    val y = if ("y" in present) readUnit(body.opt("y")) ?: return null else null
    val x2 = if ("x2" in present) readUnit(body.opt("x2")) ?: return null else null
    val y2 = if ("y2" in present) readUnit(body.opt("y2")) ?: return null else null
    val durationMs =
        if ("durationMs" in present) readWholeLong(body.opt("durationMs"))?.toIntOrNull() ?: return null else null
    val dy =
        if ("dy" in present) {
            // A dy that rounds to 0f would map to a stationary stroke, which Android treats as a tap.
            readFinite(body.opt("dy"))?.takeIf { it.toFloat() != 0f && it in -10.0..10.0 } ?: return null
        } else {
            null
        }
    val scale =
        if ("scale" in present) {
            readFinite(body.opt("scale"))?.takeIf { it in 0.25..4.0 && abs(it - 1.0) >= 0.01 } ?: return null
        } else {
            null
        }
    val keyName =
        if ("keyName" in present) {
            (body.opt("keyName") as? String)?.takeIf {
                if (kind == InputKind.GLOBAL) GlobalAction.fromWire(it) != null else NamedKey.fromWire(it) != null
            } ?: return null
        } else {
            null
        }
    val meta = if ("meta" in present) readWholeLong(body.opt("meta"))?.takeIf { it in 0L..7L } ?: return null else 0L
    val text = if ("text" in present) normaliseInputText(body.opt("text") as? String) ?: return null else null
    val phase = if ("phase" in present) TouchPhase.fromWire(body.opt("phase") as? String) ?: return null else null

    return PhoneScreenInbound.Input(
        sessionId = sessionId,
        seq = seq,
        streamSerial = streamSerial,
        kind = kind,
        x = x,
        y = y,
        x2 = x2,
        y2 = y2,
        durationMs = durationMs,
        dy = dy?.toFloat(),
        scale = scale?.toFloat(),
        keyName = keyName,
        meta = meta.toInt(),
        text = text,
        phase = phase,
    )
}

// Whole numbers only: org.json yields Integer/Long for those and Double/BigDecimal once there is a point or exponent.
private fun readWholeLong(value: Any?): Long? =
    when (value) {
        is Int -> value.toLong()
        is Long -> value
        else -> null
    }

private fun Long.toIntOrNull(): Int? = if (this in Int.MIN_VALUE..Int.MAX_VALUE) toInt() else null

private fun readFinite(value: Any?): Double? = (value as? Number)?.toDouble()?.takeIf { it.isFinite() }

private fun readUnit(value: Any?): Float? = readFinite(value)?.takeIf { it in 0.0..1.0 }?.toFloat()

/** 1..4096 UTF-16 units; CRLF becomes LF, and lone surrogates or C0 controls other than LF and Tab refuse it. */
internal fun normaliseInputText(raw: String?): String? {
    if (raw == null) return null
    // Measured after normalising, as the PC does (PhoneScreenInputValidation.TryNormalizeText).
    val text = raw.replace("\r\n", "\n")
    if (text.isEmpty() || text.length > PhoneScreenWire.TEXT_MAX) return null
    for (i in text.indices) {
        val c = text[i]
        val ok =
            when {
                c == '\n' || c == '\t' -> true
                c < ' ' -> false
                c.isHighSurrogate() -> i + 1 < text.length && text[i + 1].isLowSurrogate()
                c.isLowSurrogate() -> i > 0 && text[i - 1].isHighSurrogate()
                else -> true
            }
        if (!ok) return null
    }
    return text
}

/**
 * The PC's name is shown in the consent step, so it must not be able to fake or reorder that text:
 * control characters and bidi overrides go, then it is trimmed and cut to 40 characters.
 */
internal fun sanitizePcName(raw: String): String {
    val cleaned = raw.filterNot { Character.isISOControl(it) || it in BIDI_CONTROLS }.trim()
    if (cleaned.length <= PhoneScreenWire.PC_NAME_MAX) return cleaned
    var cut = cleaned.take(PhoneScreenWire.PC_NAME_MAX)
    if (cut.last().isHighSurrogate()) cut = cut.dropLast(1)
    return cut.trimEnd()
}

private val BIDI_CONTROLS =
    setOf(
        '‎', '‏', '؜',
        '‪', '‫', '‬', '‭', '‮',
        '⁦', '⁧', '⁨', '⁩',
    )
