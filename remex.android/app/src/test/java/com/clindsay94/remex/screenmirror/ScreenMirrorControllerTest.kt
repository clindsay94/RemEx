package com.clindsay94.remex.screenmirror

import com.clindsay94.remex.screenmirror.FakeMirrorPorts.Companion.requestJson
import com.clindsay94.remex.screenmirror.FakeMirrorPorts.Companion.sessionJson
import kotlinx.coroutines.test.runTest
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ScreenMirrorControllerTest {
    private val ports = FakeMirrorPorts()
    private val controller = ports.controller()
    private val config = MirrorStreamConfig(576, 1280, 30, 4000, MirrorPreset.BALANCED)

    private fun goLive(requestId: String = "r1") {
        controller.onMessage(requestJson(requestId = requestId))
        assertTrue(controller.onConsentResult(requestId, granted = true))
        controller.onCaptureStarted(config)
        assertEquals(MirrorState.Live(requestId, config), controller.state.value)
    }

    private fun awaitConsent(requestId: String = "r1", inReplyTo: String? = null) {
        controller.onMessage(requestJson(requestId = requestId, inReplyTo = inReplyTo))
        assertTrue(controller.state.value is MirrorState.AwaitingConsent)
    }

    private fun assertIdle(lastStop: MirrorStopReason?) = assertEquals(MirrorState.Idle(lastStop), controller.state.value)

    private fun assertOneStopped(sessionId: String, reason: MirrorStopReason) {
        val stopped = ports.sender.stopped()
        assertEquals(1, stopped.size)
        assertEquals(sessionId, stopped.single().getString("sessionId"))
        assertEquals(reason.wire, stopped.single().getString("reason"))
    }

    // --- requests ---

    @Test
    fun request_whileLive_answersBusy() {
        goLive()

        controller.onMessage(requestJson(requestId = "r2"))

        val busy = ports.sender.responses().single { it.getString("requestId") == "r2" }
        assertFalse(busy.getBoolean("accepted"))
        assertEquals(PhoneScreenReasons.BUSY, busy.getString("reason"))
        assertEquals(MirrorState.Live("r1", config), controller.state.value)
        assertEquals(1, ports.prompter.shown.size)
    }

    @Test
    fun request_whileLocked_answersLocked_showsNoPrompt() {
        ports.device.locked = true

        controller.onMessage(requestJson())

        val response = ports.sender.responses().single()
        assertFalse(response.getBoolean("accepted"))
        assertEquals(PhoneScreenReasons.LOCKED, response.getString("reason"))
        assertTrue(ports.prompter.shown.isEmpty())
        assertIdle(null)
    }

    @Test
    fun request_withoutEncoder_answersUnsupported() {
        ports.device.encoder = false

        controller.onMessage(requestJson())

        assertEquals(PhoneScreenReasons.UNSUPPORTED, ports.sender.responses().single().getString("reason"))
        assertTrue(ports.prompter.shown.isEmpty())
    }

    @Test
    fun request_whileThermalCritical_answersThermal() {
        controller.onThermal(MirrorThermal.CRITICAL)

        controller.onMessage(requestJson())

        assertEquals(PhoneScreenReasons.THERMAL, ports.sender.responses().single().getString("reason"))
        assertTrue(ports.prompter.shown.isEmpty())
    }

    @Test
    fun request_showsPromptWithPcNameAndPickOneApp() {
        ports.settings.pickOneApp = true

        awaitConsent()

        val prompt = ports.prompter.shown.single()
        assertEquals("r1", prompt.requestId)
        assertEquals("Desk PC", prompt.pcName)
        assertFalse(prompt.lowBattery)
        assertFalse(prompt.skipRemExStep)
        assertTrue(prompt.pickOneApp)
        assertTrue(ports.sender.responses().isEmpty())
    }

    private fun acceptedCapabilities(): JSONObject =
        ports.sender.responses().single { it.getBoolean("accepted") }.getJSONObject("capabilities")

    @Test
    fun wantsControl_available_reportsControlTrue_noPicker() {
        ports.settings.pickOneApp = true
        ports.controlStatus.available = true

        controller.onMessage(requestJson(wantsControl = true))
        controller.onConsentResult("r1", granted = true)

        val prompt = ports.prompter.shown.single()
        assertFalse(prompt.pickOneApp)
        assertTrue(prompt.control)
        assertFalse(ports.capture.starts.single().pickOneApp)
        assertTrue(acceptedCapabilities().getBoolean("control"))
        assertTrue(acceptedCapabilities().getBoolean("typing"))
        assertEquals(MirrorCapabilities(control = true, typing = true), ports.capture.capabilityChanges.last())
    }

    @Test
    fun wantsControl_unavailable_keepsPicker_reportsFalse() {
        // The PC now always asks for control, so control being off must not take "pick one app" away.
        ports.settings.pickOneApp = true
        ports.controlStatus.available = false

        controller.onMessage(requestJson(wantsControl = true))
        controller.onConsentResult("r1", granted = true)

        val prompt = ports.prompter.shown.single()
        assertTrue(prompt.pickOneApp)
        assertFalse(prompt.control)
        assertTrue(ports.capture.starts.single().pickOneApp)
        assertFalse(acceptedCapabilities().getBoolean("control"))
        assertFalse(acceptedCapabilities().getBoolean("typing"))
    }

    @Test
    fun controlAvailable_butNotAskedFor_reportsFalse_keepsPicker() {
        ports.settings.pickOneApp = true
        ports.controlStatus.available = true

        controller.onMessage(requestJson(wantsControl = false))
        controller.onConsentResult("r1", granted = true)

        assertTrue(ports.prompter.shown.single().pickOneApp)
        assertFalse(ports.prompter.shown.single().control)
        assertFalse(acceptedCapabilities().getBoolean("control"))
    }

    @Test
    fun controlNotAskedFor_inputArrives_nothingIsPerformed() =
        runTest {
            ports.controlStatus.available = true
            ports.controlStatus.serviceConnected = true
            controller.onMessage(requestJson(wantsControl = false))
            controller.onConsentResult("r1", granted = true)
            controller.onCaptureStarted(config)

            val device = FakeControlPorts().apply { reportedFor = { controller.capabilities() } }
            val gate = ControlGate(buildEnabled = true, device) { 0L }
            val tap = PhoneScreenInbound.Input("r1", 1, 1, InputKind.TAP, 0.5f, 0.5f, null, null, null, null, null, null, 0, null)

            assertEquals(ControlRefusal.NOT_OFFERED, gate.onInput(tap, ControlSession("r1", CapturedScope.SCREEN, 1)))
            assertTrue(device.performed.isEmpty())
        }

    @Test
    fun refusal_reportsAllCapabilitiesFalse() {
        ports.controlStatus.available = true
        ports.device.locked = true
        controller.onMessage(requestJson(requestId = "r1", wantsControl = true))
        ports.device.locked = false
        controller.onMessage(requestJson(requestId = "r2", wantsControl = true))
        controller.onConsentResult("r2", granted = false)

        val responses = ports.sender.responses()
        assertEquals(2, responses.size)
        for (response in responses) {
            assertFalse(response.getBoolean("accepted"))
            val caps = response.getJSONObject("capabilities")
            for (key in listOf("control", "typing", "apps", "copy")) assertFalse(key, caps.getBoolean(key))
        }
        assertTrue(ports.capture.capabilityChanges.isEmpty())
    }

    @Test
    fun serviceDisconnect_resendsMetaWithControlFalse() {
        ports.controlStatus.available = true
        controller.onMessage(requestJson(wantsControl = true))
        controller.onConsentResult("r1", granted = true)
        controller.onCaptureStarted(config)
        assertEquals(MirrorCapabilities(control = true, typing = true), ports.capture.capabilityChanges.last())
        val before = ports.capture.capabilityChanges.size

        ports.controlStatus.serviceConnected = false
        controller.onControlStatusChanged()

        assertEquals(before + 1, ports.capture.capabilityChanges.size)
        assertEquals(MirrorCapabilities.NONE, ports.capture.capabilityChanges.last())
        // Nothing changed, nothing re-sent.
        controller.onControlStatusChanged()
        assertEquals(before + 1, ports.capture.capabilityChanges.size)
    }

    @Test
    fun switchTurnedOnMidSession_resendsMetaWithControlTrue() {
        ports.controlStatus.available = false
        controller.onMessage(requestJson(wantsControl = true))
        controller.onConsentResult("r1", granted = true)
        controller.onCaptureStarted(config)
        assertFalse(acceptedCapabilities().getBoolean("control"))

        ports.controlStatus.available = true
        controller.onControlStatusChanged()

        assertEquals(MirrorCapabilities(control = true, typing = true), ports.capture.capabilityChanges.last())
        assertEquals(MirrorCapabilities(control = true, typing = true), controller.capabilities())

        // After the share ends a change is nobody's business.
        controller.stop(MirrorStopReason.USER)
        val after = ports.capture.capabilityChanges.size
        ports.controlStatus.available = false
        controller.onControlStatusChanged()
        assertEquals(after, ports.capture.capabilityChanges.size)
        assertEquals(MirrorCapabilities.NONE, controller.capabilities())
    }

    @Test
    fun oneAppShare_neverReportsControl() {
        ports.settings.pickOneApp = true
        ports.controlStatus.available = false
        controller.onMessage(requestJson(wantsControl = true))
        controller.onConsentResult("r1", granted = true)
        controller.onCaptureStarted(config)

        // The picker was offered, so the capture may be one app: turning control on later changes nothing.
        ports.controlStatus.available = true
        controller.onControlStatusChanged()
        assertEquals(MirrorCapabilities.NONE, controller.capabilities())
        assertTrue(ports.capture.capabilityChanges.none { it.control })
    }

    @Test
    fun malformedMessage_isIgnored() {
        controller.onMessage("not json")
        controller.onMessage(null)

        assertTrue(ports.sender.sent.isEmpty())
        assertIdle(null)
    }

    // --- consent ---

    @Test
    fun accepted_onlyAfterGrant() {
        awaitConsent()
        assertTrue(ports.sender.responses().none { it.getBoolean("accepted") })
        assertTrue(ports.capture.starts.isEmpty())

        assertTrue(controller.onConsentResult("r1", granted = true))

        val accepted = ports.sender.responses().single()
        assertTrue(accepted.getBoolean("accepted"))
        assertEquals("r1", accepted.getString("requestId"))
        assertEquals(MirrorState.Starting("r1"), controller.state.value)
        assertEquals(
            FakeCapture.Start("r1", "tok-1", false, MirrorLimits(1280, 30, 4000)),
            ports.capture.starts.single(),
        )
    }

    @Test
    fun started_onlyFromCaptureStarted() {
        awaitConsent()
        controller.onConsentResult("r1", granted = true)
        assertTrue(ports.sender.states().isEmpty())

        controller.onCaptureStarted(config)

        val started = ports.sender.states().single()
        assertEquals("started", started.getString("state"))
        assertEquals("r1", started.getString("sessionId"))
    }

    @Test
    fun declined_answersDeclined() {
        awaitConsent()

        assertFalse(controller.onConsentResult("r1", granted = false))

        val response = ports.sender.responses().single()
        assertFalse(response.getBoolean("accepted"))
        assertEquals(PhoneScreenReasons.DECLINED, response.getString("reason"))
        assertTrue(ports.capture.starts.isEmpty())
        assertIdle(null)
    }

    @Test
    fun lowBattery_refused_answersBattery() {
        ports.device.battery = 14

        awaitConsent()
        val prompt = ports.prompter.shown.single()
        assertTrue(prompt.lowBattery)
        assertEquals(14, prompt.batteryPercent)
        assertTrue((controller.state.value as MirrorState.AwaitingConsent).lowBattery)

        controller.onConsentResult("r1", granted = false)

        assertEquals(PhoneScreenReasons.BATTERY, ports.sender.responses().single().getString("reason"))
    }

    @Test
    fun lowBattery_whileCharging_isNotLow() {
        ports.device.battery = 10
        ports.device.charging = true

        awaitConsent()

        assertFalse(ports.prompter.shown.single().lowBattery)
    }

    @Test
    fun consentExpiry_answersExpired() {
        awaitConsent()

        ports.scheduler.advanceBy(84_999)
        assertTrue(ports.sender.responses().isEmpty())

        ports.scheduler.advanceBy(1)

        val response = ports.sender.responses().single()
        assertFalse(response.getBoolean("accepted"))
        assertEquals(PhoneScreenReasons.EXPIRED, response.getString("reason"))
        assertEquals(listOf("r1"), ports.prompter.dismissed)
        assertIdle(MirrorStopReason.EXPIRED)
    }

    @Test
    fun grantAfterExpiry_startsNothing() {
        awaitConsent()
        ports.scheduler.advanceBy(85_000)

        assertFalse(controller.onConsentResult("r1", granted = true))

        assertTrue(ports.capture.starts.isEmpty())
        assertTrue(ports.sender.responses().none { it.getBoolean("accepted") })
        assertIdle(MirrorStopReason.EXPIRED)
    }

    @Test
    fun grantAfterLock_startsNothing() {
        awaitConsent()
        controller.onLockedOrScreenOff()

        assertFalse(controller.onConsentResult("r1", granted = true))

        assertTrue(ports.capture.starts.isEmpty())
        assertTrue(ports.sender.responses().none { it.getBoolean("accepted") })
        assertEquals(listOf("r1"), ports.prompter.dismissed)
        assertIdle(MirrorStopReason.LOCKED)
    }

    @Test
    fun grantAfterPcStop_startsNothing() {
        awaitConsent()
        controller.onMessage(sessionJson(PhoneScreenWire.STOP, "phoneScreenStop", "r1"))
        assertIdle(MirrorStopReason.PC)

        assertFalse(controller.onConsentResult("r1", granted = true))

        assertTrue(ports.capture.starts.isEmpty())
    }

    @Test
    fun grantForAnotherRequest_startsNothing() {
        awaitConsent()

        assertFalse(controller.onConsentResult("other", granted = true))

        assertTrue(ports.capture.starts.isEmpty())
        assertTrue(controller.state.value is MirrorState.AwaitingConsent)
    }

    @Test
    fun grant_cancelsTheExpiry() {
        awaitConsent()
        controller.onConsentResult("r1", granted = true)

        ports.scheduler.advanceBy(120_000)

        assertTrue(ports.sender.responses().none { it.optString("reason") == PhoneScreenReasons.EXPIRED })
        assertEquals(MirrorState.Starting("r1"), controller.state.value)
    }

    // --- stopping ---

    @Test
    fun stop_twice_sendsOneStoppedAndStopsCaptureOnce() {
        goLive()

        controller.stop(MirrorStopReason.USER)
        controller.stop(MirrorStopReason.USER)

        assertEquals(1, ports.capture.stops)
        assertOneStopped("r1", MirrorStopReason.USER)
        assertIdle(MirrorStopReason.USER)
    }

    @Test
    fun everyStopReason_endsIdle() {
        for ((index, reason) in MirrorStopReason.entries.withIndex()) {
            val local = FakeMirrorPorts()
            val c = local.controller()
            c.onMessage(requestJson(requestId = "r$index"))
            c.onConsentResult("r$index", granted = true)
            c.onCaptureStarted(config)

            c.stop(reason)

            assertEquals(reason.name, MirrorState.Idle(reason), c.state.value)
            assertEquals(reason.name, 1, local.capture.stops)
            assertEquals(reason.name, reason.wire, local.sender.stopped().single().getString("reason"))
        }
    }

    @Test
    fun stopReasons_matchTheWireContract() {
        assertEquals(
            listOf("user", "pc", "system", "locked", "thermal", "battery", "disconnected", "uplink", "expired", "error"),
            MirrorStopReason.entries.map { it.wire },
        )
    }

    @Test
    fun pcStop_forThisSession_stopsWithPc() {
        goLive()

        controller.onMessage(sessionJson(PhoneScreenWire.STOP, "phoneScreenStop", "r1"))

        assertOneStopped("r1", MirrorStopReason.PC)
        assertEquals(1, ports.capture.stops)
    }

    @Test
    fun pcStop_forAnotherSession_isIgnored() {
        goLive()

        controller.onMessage(sessionJson(PhoneScreenWire.STOP, "phoneScreenStop", "other"))

        assertTrue(ports.sender.stopped().isEmpty())
        assertEquals(MirrorState.Live("r1", config), controller.state.value)
    }

    @Test
    fun lock_whileLive_stopsWithLocked() {
        goLive()

        controller.onLockedOrScreenOff()

        assertOneStopped("r1", MirrorStopReason.LOCKED)
        assertEquals(1, ports.capture.stops)
        assertIdle(MirrorStopReason.LOCKED)
    }

    @Test
    fun afterLockStop_unlockDoesNotResume() {
        goLive()
        controller.onLockedOrScreenOff()
        ports.device.locked = false

        controller.onBattery(90, charging = true)
        controller.onThermal(MirrorThermal.NONE)
        ports.scheduler.advanceBy(200_000)

        assertEquals(1, ports.capture.starts.size)
        assertIdle(MirrorStopReason.LOCKED)
        assertEquals(1, ports.sender.states().count { it.getString("state") == "started" })
    }

    @Test
    fun thermalCritical_stops() {
        goLive()

        controller.onThermal(MirrorThermal.CRITICAL)

        assertOneStopped("r1", MirrorStopReason.THERMAL)
        assertIdle(MirrorStopReason.THERMAL)
    }

    @Test
    fun thermalSevere_stepsDown_keepsLive() {
        goLive()

        controller.onThermal(MirrorThermal.SEVERE)

        assertEquals(listOf(MirrorPreset.BATTERY), ports.capture.stepDowns)
        assertEquals(MirrorState.Live("r1", config), controller.state.value)
        assertTrue(ports.sender.stopped().isEmpty())
    }

    @Test
    fun thermalModerate_doesNothing() {
        goLive()

        controller.onThermal(MirrorThermal.MODERATE)

        assertTrue(ports.capture.stepDowns.isEmpty())
        assertTrue(ports.sender.stopped().isEmpty())
    }

    @Test
    fun batteryAtFive_stops() {
        goLive()

        controller.onBattery(6, charging = false)
        controller.onBattery(5, charging = true)
        assertTrue(ports.sender.stopped().isEmpty())

        controller.onBattery(5, charging = false)

        assertOneStopped("r1", MirrorStopReason.BATTERY)
        assertIdle(MirrorStopReason.BATTERY)
    }

    @Test
    fun controlDisconnect_stops() {
        goLive()

        controller.onControlDisconnected()

        assertOneStopped("r1", MirrorStopReason.DISCONNECTED)
        assertEquals(1, ports.capture.stops)
    }

    @Test
    fun projectionStopped_sendsStopped_closesCapture() {
        goLive()

        controller.onProjectionStopped()

        assertOneStopped("r1", MirrorStopReason.SYSTEM)
        assertEquals(1, ports.capture.stops)
        assertIdle(MirrorStopReason.SYSTEM)
    }

    @Test
    fun uplinkClosed_stopsWithUplink() {
        goLive()

        controller.onUplinkClosed()

        assertOneStopped("r1", MirrorStopReason.UPLINK)
    }

    @Test
    fun uplinkClosed_whileAwaitingConsent_isIgnored() {
        awaitConsent()

        controller.onUplinkClosed()

        assertTrue(controller.state.value is MirrorState.AwaitingConsent)
    }

    @Test
    fun keyframeAndTune_reachCaptureOnlyForTheLiveSession() {
        goLive()

        controller.onMessage(sessionJson(PhoneScreenWire.KEYFRAME, "phoneScreenKeyframe", "r1"))
        controller.onMessage(sessionJson(PhoneScreenWire.KEYFRAME, "phoneScreenKeyframe", "other"))
        controller.onMessage(
            sessionJson(PhoneScreenWire.TUNE, "phoneScreenTune", "r1") { put("fps", 5).put("bitrateKbps", 1000) },
        )
        controller.onMessage(
            sessionJson(PhoneScreenWire.TUNE, "phoneScreenTune", "other") { put("fps", 60).put("bitrateKbps", 9000) },
        )

        assertEquals(1, ports.capture.keyframes)
        assertEquals(listOf(5 to 1000), ports.capture.tunes)
    }

    // --- offers ---

    @Test
    fun offer_sendsOfferEnvelope() {
        assertTrue(controller.offer())

        assertEquals("offer-1", ports.sender.offers().single().getString("offerId"))
    }

    @Test
    fun offer_twiceWithin5s_secondRefused() {
        assertTrue(controller.offer())
        ports.scheduler.advanceBy(4_999)

        assertFalse(controller.offer())
        assertEquals(1, ports.sender.offers().size)

        ports.scheduler.advanceBy(1)
        assertTrue(controller.offer())
        assertEquals(2, ports.sender.offers().size)
    }

    @Test
    fun offer_whenSendFails_isRefusedAndNotCounted() {
        ports.sender.accept = false
        assertFalse(controller.offer())

        ports.sender.accept = true
        assertTrue(controller.offer())
    }

    @Test
    fun offer_whileLive_refused() {
        goLive()

        assertFalse(controller.offer())
    }

    @Test
    fun offer_noRequestWithin10s_reportsNoAnswer() {
        controller.offer()

        ports.scheduler.advanceBy(9_999)
        assertEquals(0, ports.prompter.noAnswer)

        ports.scheduler.advanceBy(1)
        assertEquals(1, ports.prompter.noAnswer)
    }

    @Test
    fun offer_answeredWithin10s_reportsNothing() {
        controller.offer()
        ports.scheduler.advanceBy(3_000)
        controller.onMessage(requestJson(inReplyTo = "offer-1"))

        ports.scheduler.advanceBy(20_000)

        assertEquals(0, ports.prompter.noAnswer)
    }

    @Test
    fun inReplyTo_ownOffer_skipsPrompt() {
        controller.offer()

        awaitConsent(inReplyTo = "offer-1")

        assertTrue(ports.prompter.shown.single().skipRemExStep)
        assertTrue(ports.sender.responses().isEmpty())
    }

    @Test
    fun inReplyTo_unknownOffer_stillPrompts() {
        controller.offer()

        awaitConsent(inReplyTo = "offer-999")

        assertFalse(ports.prompter.shown.single().skipRemExStep)
    }

    @Test
    fun inReplyTo_ownOfferOlderThan90s_stillPrompts() {
        controller.offer()
        ports.scheduler.advanceBy(90_001)

        awaitConsent(inReplyTo = "offer-1")

        assertFalse(ports.prompter.shown.single().skipRemExStep)
    }

    @Test
    fun inReplyTo_ownOffer_isSingleUse() {
        controller.offer()
        awaitConsent(requestId = "r1", inReplyTo = "offer-1")
        controller.onConsentResult("r1", granted = false)

        awaitConsent(requestId = "r2", inReplyTo = "offer-1")

        assertFalse(ports.prompter.shown.last().skipRemExStep)
    }

    @Test
    fun inReplyTo_ownOffer_withLowBattery_stillShowsTheRemExStep() {
        ports.device.battery = 10
        controller.offer()

        awaitConsent(inReplyTo = "offer-1")

        val prompt = ports.prompter.shown.single()
        assertTrue(prompt.lowBattery)
        assertFalse(prompt.skipRemExStep)
    }
}
