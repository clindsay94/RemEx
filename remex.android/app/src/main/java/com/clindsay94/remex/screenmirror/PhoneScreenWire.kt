package com.clindsay94.remex.screenmirror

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

    fun offerJson(offerId: String): String = envelope(OFFER, "phoneScreenOffer", JSONObject().put("offerId", offerId))

    /** Phase 1 grants nothing beyond viewing, so every capability is false. */
    fun responseJson(requestId: String, accepted: Boolean, reason: String?): String {
        val capabilities =
            JSONObject()
                .put("control", false)
                .put("typing", false)
                .put("apps", false)
                .put("copy", false)
        val body =
            JSONObject()
                .put("requestId", requestId)
                .put("accepted", accepted)
                .put("reason", reason ?: JSONObject.NULL)
                .put("capabilities", capabilities)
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
