package com.clindsay94.remex.screenmirror

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.util.UUID

enum class MirrorStopReason(val wire: String) {
    USER("user"),
    PC("pc"),
    SYSTEM("system"),
    LOCKED("locked"),
    THERMAL("thermal"),
    BATTERY("battery"),
    DISCONNECTED("disconnected"),
    UPLINK("uplink"),
    EXPIRED("expired"),
    ERROR("error"),
}

/** The values of `android.os.PowerManager.THERMAL_STATUS_*`, kept here so this package stays pure. */
object MirrorThermal {
    const val NONE = 0
    const val LIGHT = 1
    const val MODERATE = 2
    const val SEVERE = 3
    const val CRITICAL = 4
    const val EMERGENCY = 5
    const val SHUTDOWN = 6
}

sealed interface MirrorState {
    data class Idle(val lastStop: MirrorStopReason?) : MirrorState

    data class AwaitingConsent(val request: PhoneScreenInbound.Request, val lowBattery: Boolean) : MirrorState

    data class Starting(val sessionId: String) : MirrorState

    data class Live(val sessionId: String, val config: MirrorStreamConfig) : MirrorState
}

/**
 * The phone side of one screen-sharing session (spec §4, plan B-T2). [stop] is the only way out of
 * a session and is idempotent, so every stop source (notification, system chip, PC, lock, thermal,
 * battery, disconnect) can call it without coordinating.
 *
 * Entry points may arrive on any thread; all state changes happen under one lock.
 */
class ScreenMirrorController(
    private val sender: MirrorControlSender,
    private val device: MirrorDevice,
    private val prompter: MirrorConsentPrompter,
    private val capture: MirrorCapture,
    private val scheduler: MirrorScheduler,
    private val settings: MirrorSettings,
    private val controlStatus: MirrorControlStatus,
    private val clock: () -> Long,
    private val newOfferId: () -> String = { UUID.randomUUID().toString() },
) {
    private val lock = Any()
    private val _state = MutableStateFlow<MirrorState>(MirrorState.Idle(null))
    val state: StateFlow<MirrorState> = _state.asStateFlow()

    private var sessionId: String? = null
    private var pickOneApp = false
    private var wantsControl = false
    private var reported = MirrorCapabilities.NONE
    private var consentExpiry: MirrorScheduler.Cancel? = null
    private var thermalStatus = MirrorThermal.NONE

    private var lastOfferId: String? = null
    private var lastOfferAt: Long? = null
    private var unansweredOfferId: String? = null
    private var offerAnswerTimer: MirrorScheduler.Cancel? = null

    fun onMessage(json: String?) {
        when (val message = parsePhoneScreen(json)) {
            is PhoneScreenInbound.Request -> onRequest(message)
            is PhoneScreenInbound.Stop ->
                synchronized(lock) {
                    if (_state.value !is MirrorState.Idle && sessionId == message.sessionId) stop(MirrorStopReason.PC)
                }
            is PhoneScreenInbound.Keyframe ->
                synchronized(lock) {
                    if (isLive(message.sessionId)) capture.requestKeyframe()
                }
            is PhoneScreenInbound.Tune ->
                synchronized(lock) {
                    if (isLive(message.sessionId)) capture.tune(message.fps, message.bitrateKbps)
                }
            // Input belongs on the session's own /ws/phone-screen socket, never on /ws.
            is PhoneScreenInbound.Input, is PhoneScreenInbound.Ignored -> Unit
        }
    }

    /** Sends `phone_screen_offer` (tile or Home card). False when refused or not sent. */
    fun offer(): Boolean =
        synchronized(lock) {
            if (_state.value !is MirrorState.Idle) return false
            val now = clock()
            val last = lastOfferAt
            if (last != null && now - last < OFFER_COOLDOWN_MS) return false

            val offerId = newOfferId()
            if (!sender.send(PhoneScreenWire.offerJson(offerId))) return false
            lastOfferId = offerId
            lastOfferAt = now
            unansweredOfferId = offerId
            offerAnswerTimer?.cancel()
            offerAnswerTimer = scheduler.after(OFFER_ANSWER_MS) { onOfferUnanswered(offerId) }
            true
        }

    /**
     * The outcome of the consent step and Android's dialog. Returns true only when the grant started
     * capture; on false the caller must release the projection result it holds, because the request
     * expired, was stopped, or is not the pending one.
     */
    fun onConsentResult(requestId: String, granted: Boolean): Boolean =
        synchronized(lock) {
            val current = _state.value
            if (current !is MirrorState.AwaitingConsent || current.request.requestId != requestId) return false
            cancelConsentExpiry()

            if (!granted) {
                val reason = if (current.lowBattery) PhoneScreenReasons.BATTERY else PhoneScreenReasons.DECLINED
                _state.value = MirrorState.Idle(null)
                sender.send(PhoneScreenWire.responseJson(requestId, accepted = false, reason = reason))
                return false
            }

            val request = current.request
            _state.value = MirrorState.Starting(requestId)
            // Before capture starts, so the first meta carries the same report as the response.
            reported = sessionCapabilities()
            capture.capabilitiesChanged(reported)
            sender.send(PhoneScreenWire.responseJson(requestId, accepted = true, reason = null, capabilities = reported))
            capture.start(
                sessionId = requestId,
                token = request.streamToken,
                pickOneApp = pickOneApp,
                limits = MirrorLimits(request.maxLongEdge, request.maxFps, request.bitrateKbps),
            )
            true
        }

    fun onCaptureStarted(config: MirrorStreamConfig) {
        synchronized(lock) {
            when (val current = _state.value) {
                is MirrorState.Starting -> {
                    _state.value = MirrorState.Live(current.sessionId, config)
                    sender.send(PhoneScreenWire.stateJson(current.sessionId, started = true, reason = null))
                }
                is MirrorState.Live -> _state.value = current.copy(config = config)
                else -> Unit
            }
        }
    }

    /**
     * The switch or the control service changed. A running share re-reports, in either direction, so the PC
     * never sends input the phone will drop and never misses control coming back.
     */
    fun onControlStatusChanged() {
        synchronized(lock) {
            val current = _state.value
            if (current !is MirrorState.Starting && current !is MirrorState.Live) return
            val next = sessionCapabilities()
            if (next == reported) return
            reported = next
            capture.capabilitiesChanged(next)
        }
    }

    /** What the running share last reported; nothing when no share is starting or live. */
    fun capabilities(): MirrorCapabilities =
        synchronized(lock) {
            val current = _state.value
            if (current is MirrorState.Starting || current is MirrorState.Live) reported else MirrorCapabilities.NONE
        }

    private fun sessionCapabilities(): MirrorCapabilities =
        if (wantsControl) controlStatus.capabilities(CapturedScope.of(pickOneApp)) else MirrorCapabilities.NONE

    /** No resume afterwards: sharing again takes a new request (spec §4). */
    fun onLockedOrScreenOff() = stop(MirrorStopReason.LOCKED)

    fun onThermal(status: Int) {
        synchronized(lock) {
            thermalStatus = status
            val current = _state.value
            if (current is MirrorState.Idle) return
            if (status >= MirrorThermal.CRITICAL) {
                stop(MirrorStopReason.THERMAL)
            } else if (status >= MirrorThermal.SEVERE && current is MirrorState.Live) {
                capture.stepDown(MirrorPreset.BATTERY)
            }
        }
    }

    fun onBattery(percent: Int, charging: Boolean) {
        if (!charging && percent <= CRITICAL_BATTERY_PERCENT) stop(MirrorStopReason.BATTERY)
    }

    fun onControlDisconnected() = stop(MirrorStopReason.DISCONNECTED)

    fun onProjectionStopped() = stop(MirrorStopReason.SYSTEM)

    fun onUplinkClosed() {
        synchronized(lock) {
            val current = _state.value
            if (current is MirrorState.Starting || current is MirrorState.Live) stop(MirrorStopReason.UPLINK)
        }
    }

    fun stop(reason: MirrorStopReason) {
        synchronized(lock) {
            val current = _state.value
            if (current is MirrorState.Idle) return
            val id = sessionId ?: return
            cancelConsentExpiry()
            // Idle first: capture.stop() can call back into onProjectionStopped on this thread.
            _state.value = MirrorState.Idle(reason)
            if (current is MirrorState.AwaitingConsent) prompter.dismiss(id)
            if (current is MirrorState.Starting || current is MirrorState.Live) capture.stop()
            sender.send(PhoneScreenWire.stateJson(id, started = false, reason = reason.wire))
        }
    }

    private fun onRequest(request: PhoneScreenInbound.Request) {
        synchronized(lock) {
            unansweredOfferId = null
            offerAnswerTimer?.cancel()
            offerAnswerTimer = null

            val refusal =
                when {
                    _state.value !is MirrorState.Idle -> PhoneScreenReasons.BUSY
                    device.isLocked() -> PhoneScreenReasons.LOCKED
                    !device.hasEncoder() -> PhoneScreenReasons.UNSUPPORTED
                    thermalStatus >= MirrorThermal.CRITICAL -> PhoneScreenReasons.THERMAL
                    else -> null
                }
            if (refusal != null) {
                sender.send(PhoneScreenWire.responseJson(request.requestId, accepted = false, reason = refusal))
                return
            }

            val percent = device.batteryPercent()
            val lowBattery = percent < LOW_BATTERY_PERCENT && !device.isCharging()
            val fromOwnOffer = consumeOwnOffer(request.inReplyTo)
            sessionId = request.requestId
            wantsControl = request.wantsControl
            reported = MirrorCapabilities.NONE
            // Only a share the PC may actually control skips the picker: one app cannot be controlled.
            val control = wantsControl && controlStatus.capabilities(CapturedScope.SCREEN).control
            pickOneApp = settings.pickOneApp() && !control
            _state.value = MirrorState.AwaitingConsent(request, lowBattery)
            val requestId = request.requestId
            consentExpiry = scheduler.after(CONSENT_BUDGET_MS) { onConsentExpired(requestId) }
            prompter.show(
                MirrorConsentPrompt(
                    requestId = requestId,
                    pcName = request.pcName,
                    lowBattery = lowBattery,
                    batteryPercent = percent,
                    // Low battery keeps the RemEx step: its Continue is the only override (contract).
                    skipRemExStep = fromOwnOffer && !lowBattery,
                    pickOneApp = pickOneApp,
                    control = control,
                ),
            )
        }
    }

    private fun consumeOwnOffer(inReplyTo: String?): Boolean {
        val offerId = lastOfferId ?: return false
        val offeredAt = lastOfferAt ?: return false
        if (inReplyTo != offerId || clock() - offeredAt > OFFER_REPLY_WINDOW_MS) return false
        lastOfferId = null
        return true
    }

    private fun onConsentExpired(requestId: String) {
        synchronized(lock) {
            val current = _state.value
            if (current !is MirrorState.AwaitingConsent || current.request.requestId != requestId) return
            consentExpiry = null
            _state.value = MirrorState.Idle(MirrorStopReason.EXPIRED)
            prompter.dismiss(requestId)
            sender.send(
                PhoneScreenWire.responseJson(requestId, accepted = false, reason = PhoneScreenReasons.EXPIRED),
            )
        }
    }

    private fun onOfferUnanswered(offerId: String) {
        synchronized(lock) {
            if (unansweredOfferId != offerId) return
            unansweredOfferId = null
            offerAnswerTimer = null
            prompter.showPcDidNotAnswer()
        }
    }

    private fun cancelConsentExpiry() {
        consentExpiry?.cancel()
        consentExpiry = null
    }

    private fun isLive(id: String): Boolean {
        val current = _state.value
        return current is MirrorState.Live && current.sessionId == id
    }

    companion object {
        /** Covers the RemEx step and Android's dialog together (contract). */
        const val CONSENT_BUDGET_MS = 85_000L
        const val OFFER_COOLDOWN_MS = 5_000L
        const val OFFER_ANSWER_MS = 10_000L
        const val OFFER_REPLY_WINDOW_MS = 90_000L
        const val LOW_BATTERY_PERCENT = 15
        const val CRITICAL_BATTERY_PERCENT = 5
    }
}
