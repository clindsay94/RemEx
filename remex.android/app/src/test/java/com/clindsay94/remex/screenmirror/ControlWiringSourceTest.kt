package com.clindsay94.remex.screenmirror

import java.io.File
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * The production halves of the control path that unit tests cannot run. The phone is the trust boundary, so the
 * switch must come from DataStore on every input, and the service's input-method state is main-thread state.
 */
class ControlWiringSourceTest {
    private fun source(path: String): String =
        listOf(File("src/main/java/com/clindsay94/remex/$path"), File("app/src/main/java/com/clindsay94/remex/$path"))
            .firstOrNull { it.isFile }
            ?.readText()
            ?: error("$path not found")

    private fun body(source: String, signature: String): String {
        val start = source.indexOf(signature)
        assertTrue("$signature not found", start >= 0)
        var depth = 0
        var i = source.indexOf('{', start)
        val from = i
        while (i < source.length) {
            when (source[i]) {
                '{' -> depth++
                '}' -> if (--depth == 0) return source.substring(from, i + 1)
            }
            i++
        }
        error("unbalanced body for $signature")
    }

    private fun line(source: String, signature: String): String {
        val start = source.indexOf(signature)
        assertTrue("$signature not found", start >= 0)
        return source.substring(start, source.indexOf('\n', start).takeIf { it >= 0 } ?: source.length)
    }

    // The argument list of the first call to [name], parentheses balanced, plus whatever follows it on the line.
    private fun callAndRest(source: String, name: String): Pair<String, String> {
        val start = source.indexOf("$name(")
        assertTrue("$name( not found", start >= 0)
        var depth = 0
        var i = start + name.length
        while (i < source.length) {
            when (source[i]) {
                '(' -> depth++
                ')' -> if (--depth == 0) break
            }
            i++
        }
        val end = source.indexOf('\n', i).takeIf { it >= 0 } ?: source.length
        return source.substring(start, i + 1) to source.substring(i + 1, end)
    }

    @Test
    fun statusChanges_reachTheMetaThePcReads() {
        val mirror = source("service/ScreenMirror.kt")
        val init = body(mirror, "fun initialize(")
        val (combine, _) = callAndRest(init, "combine")
        assertTrue(combine, combine.contains("pcMayControlFlow"))
        // Android can unbind the service under a switch that stays on.
        assertTrue(combine, combine.contains("RemexControlService.connected"))
        assertTrue(init, init.contains("controller.onControlStatusChanged()"))
        val changed = line(mirror, "override fun capabilitiesChanged(")
        assertTrue(changed, changed.contains("ScreenMirrorService.resendMeta()"))
        val reported = body(body(mirror, "val controlPorts: ControlPorts"), "override fun reported(")
        assertTrue(reported, reported.contains("host.capabilities(sessionId)"))

        val service = source("service/ScreenMirrorService.kt")
        val sendMeta = body(service, "private fun sendMeta(")
        assertTrue(sendMeta, sendMeta.contains("val capabilities = host?.capabilities(id)"))
        assertTrue(sendMeta, sendMeta.contains("capabilities = capabilities,"))
    }

    @Test
    fun notification_saysThePcIsControlling_whileMetaReportsControl() {
        val service = source("service/ScreenMirrorService.kt")
        // Every capability change re-sends meta, so the title follows what the PC was last told.
        val sendMeta = body(service, "private fun sendMeta(")
        assertTrue(sendMeta, sendMeta.contains("showControlInNotification(capabilities.control)"))
        val show = body(service, "private fun showControlInNotification(")
        // On main, where teardown runs, so it cannot land after stopForeground and leave an orphan notification.
        val posted = body(show, "mainHandler.post")
        assertTrue(posted, posted.contains("if (tornDown.get()) return@post"))
        assertTrue(posted, posted.indexOf("tornDown.get()") < posted.indexOf(".notify(NOTIFICATION_ID,"))
        assertTrue(posted, posted.contains("buildNotification(plan?.pcName.orEmpty(), control)"))
        val teardown = body(service, "private fun teardown()")
        assertTrue(teardown, teardown.indexOf("tornDown.compareAndSet(false, true)") in 0 until teardown.indexOf("stopForeground("))
        val build = body(service, "private fun buildNotification(")
        assertTrue(build, build.contains("if (control) getString(R.string.screen_share_control_notification_title)"))
    }

    private fun mainRoot(): File = listOf(File("src/main/java"), File("app/src/main/java")).first { it.isDirectory }

    // Every main .kt file whose text matches [call], by file name. Anti-vacuity: the scan must have seen real sources.
    private fun callers(call: Regex): List<String> {
        val files = mainRoot().walk().filter { it.extension == "kt" }.toList()
        assertTrue("scanned no main sources", files.isNotEmpty())
        assertTrue("host file missing from the scan", files.any { it.name == HOST })
        return files.filter { call.containsMatchIn(it.readText()) }.map { it.name }
    }

    @Test
    fun settingsSwitch_goesThroughTheDisclosure() {
        val tab = source("ui/screens/ScreenSharingSettingsTab.kt")
        assertTrue(tab.contains("if (BuildConfig.CONTROL_ENABLED)"))
        // Both surfaces share one controller; neither writes the switch or the consent itself.
        assertTrue(tab.contains("rememberControlOptInController("))
        assertTrue(!tab.contains("setPcMayControl") && !tab.contains("recordPcControlConsent"))
        val home = source("ui/screens/HomeScreen.kt")
        assertTrue(home.contains("rememberControlOptInController("))
        assertTrue(!home.contains("setPcMayControl") && !home.contains("recordPcControlConsent"))

        val host = source("ui/components/$HOST")
        assertTrue(host.contains("ControlOptIn.onSwitch("))
        assertTrue(host.contains("ControlOptIn.onDisclosure(accepted = true"))
        assertTrue(host.contains("ControlOptIn.onDisclosure(accepted = false"))
        // The switch writes nothing itself; only an OptInStep does.
        val apply = body(host, "fun applyOptIn(")
        val setOn = apply.substringAfter("OptInStep.SET_ON_THEN_OPEN_SETTINGS ->").substringBefore("OptInStep.SET_OFF")
        assertTrue(setOn, setOn.indexOf("setPcMayControl(true)") in 0 until setOn.indexOf("openAccessibilitySettings("))

        val disclosure = source("ui/screens/ControlDisclosureScreen.kt")
        assertTrue(disclosure.contains("Settings.ACTION_ACCESSIBILITY_SETTINGS"))
        assertTrue(disclosure.contains("PackageInstaller.PACKAGE_SOURCE_STORE"))
        // "Settings open next" shows exactly when agreeing would open them, and only then.
        assertTrue(disclosure.contains("if (opensSettings) Text(stringResource(R.string.screen_control_disclosure_settings_next)"))
        assertTrue(
            host.contains(
                "opensSettings = ControlOptIn.onDisclosure(accepted = true, serviceEnabled = serviceOn) == " +
                    "OptInStep.SET_ON_THEN_OPEN_SETTINGS",
            ),
        )
    }

    @Test
    fun serviceOn_meansConnected_andFeedsEveryOptInDecision() {
        val host = source("ui/components/$HOST")
        // Enabled-but-not-running must not count as on: agreeing would then skip opening Settings.
        assertTrue(line(host, "val serviceOn ="), line(host, "val serviceOn =").trim() == "val serviceOn = status == ControlServiceStatus.CONNECTED")
        val decisions = Regex("""ControlOptIn\.on(?:Switch|Disclosure)\(([^)]*)\)""").findAll(host).map { it.groupValues[1] }.toList()
        // opensSettings, agree, decline, switch.
        assertTrue(decisions.toString(), decisions.size >= 4)
        for (args in decisions) assertTrue(args, args.contains("serviceEnabled = serviceOn"))
    }

    @Test
    fun homeOffer_isWiredToTheControllerTheBuildSwitchAndDismissal() {
        val home = source("ui/screens/HomeScreen.kt")
        val gated = body(home, "if (BuildConfig.CONTROL_ENABLED) {")
        assertTrue(gated, gated.contains("rememberControlOptInController("))
        // Declining the disclosure retires the offer.
        val declined = body(home, "rememberControlOptInController(settingsManager)")
        assertTrue(declined, declined.contains("settingsManager.dismissPcControlHomeOffer()"))
        assertTrue(home.contains("HomeControlOfferLogic.visible(BuildConfig.CONTROL_ENABLED, consented, dismissed)"))
        assertTrue(home.contains("HomeControlOffer(visible = showControlOffer"))
        assertTrue(home.contains("settingsManager.pcControlHomeOfferDismissedFlow"))
    }

    @Test
    fun accessibilitySettings_openOnlyAfterTheDisclosureIsAccepted() {
        // One deep link in the whole app, in the host's branch that only an accepted disclosure produces.
        val calls = callers(Regex("""(?<!fun )openAccessibilitySettings\("""))
        assertTrue(calls.toString(), calls == listOf(HOST))
        val root = mainRoot()
        assertTrue(
            !root.walk().filter { it.extension == "kt" }
                .any { it.readText().contains("ACTION_ACCESSIBILITY_SETTINGS") && it.name != "ControlDisclosureScreen.kt" },
        )
        val host = source("ui/components/$HOST")
        val apply = body(host, "fun applyOptIn(")
        val branch = apply.substringAfter("OptInStep.SET_ON_THEN_OPEN_SETTINGS ->").substringBefore("OptInStep.SET_OFF")
        assertTrue(branch, branch.contains("openAccessibilitySettings("))
    }

    @Test
    fun consent_isRecordedOnlyByAgree_beforeTheSwitchCanTurnOn() {
        val settings = source("data/SettingsManager.kt")
        assertTrue(settings.contains("booleanPreferencesKey(\"screen_pc_control_consented\")"))
        // Storage refuses "on" without consent, so no caller can skip the disclosure.
        val set = body(settings, "suspend fun setPcMayControl(")
        assertTrue(set, set.contains("prefs[screenPcMayControlKey] = enabled && prefs[screenPcControlConsentedKey] == true"))

        val host = source("ui/components/$HOST")
        val agree = body(host, "onAgree =")
        val recorded = agree.indexOf("settingsManager.recordPcControlConsent()")
        assertTrue(agree, recorded in 0 until agree.indexOf("ControlOptIn.onDisclosure(accepted = true"))
        assertTrue(agree, recorded < agree.indexOf("applyOptIn("))
        val decline = body(host, "onDecline =")
        assertTrue(decline, decline.contains("ControlOptIn.onDisclosure(accepted = false") && !decline.contains("Consent"))

        val recorders = callers(Regex("""\.recordPcControlConsent\("""))
        assertTrue(recorders.toString(), recorders == listOf(HOST))

        // Every turn-on path passes the remembered consent and the service state.
        val switches = Regex("""ControlOptIn\.onSwitch\(([^)]*)\)""").findAll(host).map { it.groupValues[1] }.toList()
        assertTrue(switches.toString(), switches.isNotEmpty())
        for (args in switches) {
            assertTrue(args, args.contains("consented = consented") && args.contains("serviceEnabled = serviceOn"))
        }
        assertTrue(host.contains("settingsManager.pcControlConsentedFlow.collectAsStateWithLifecycle(initialValue = false)"))
    }

    @Test
    fun performedInput_isNotLoggedAsDropped() {
        val service = source("service/ScreenMirrorService.kt")
        val consume = body(service, "private suspend fun consumeInputs(")
        val (_, rest) = callAndRest(consume, "onControlInput")
        // A null refusal means performed; only a missing host is WRONG_SESSION.
        assertTrue(rest, !rest.trimStart().startsWith("?:"))
        assertTrue(consume, consume.contains("ControlRefusal.WRONG_SESSION"))
    }

    @Test
    fun switch_isReadFromDataStoreOnEveryInput() {
        val settings = source("data/SettingsManager.kt")
        assertTrue(settings.contains("booleanPreferencesKey(\"screen_pc_may_control\")"))
        val now = body(settings, "suspend fun pcMayControlNow()")
        assertTrue(now, now.contains("dataStore.data.first()"))

        val mirror = source("service/ScreenMirror.kt")
        val port = body(mirror, "override suspend fun pcMayControl()")
        assertTrue(port, port.contains("pcMayControlNow()"))
        assertTrue(port, !port.contains("pcMayControlSnapshot"))
    }

    @Test
    fun everyControlPort_hasAProductionImplementation() {
        val mirror = source("service/ScreenMirror.kt")
        val wiring =
            mapOf(
                "override fun reported(sessionId: String)" to "host.capabilities(sessionId)",
                "override fun isLocked()" to "device.isLocked()",
                "override fun serviceConnected()" to "RemexControlService.connected.value",
                "override fun typingReady()" to "RemexControlService.typingReady()",
                "override fun displaySize()" to "ScreenMirrorService.displaySize()",
                "override suspend fun perform(command: ControlCommand)" to "RemexControlService.perform(command)",
            )
        val ports = body(mirror, "val controlPorts: ControlPorts")
        for ((signature, call) in wiring) {
            val member = body(ports, signature)
            assertTrue("$signature should use $call: $member", member.contains(call))
        }
        assertTrue(mirror.contains("ControlGate(BuildConfig.CONTROL_ENABLED, controlPorts"))
    }

    @Test
    fun heldTouch_isLiftedWheneverControlOrTheShareGoesAway() {
        val mirror = source("service/ScreenMirror.kt")
        val release = body(body(mirror, "val controlPorts: ControlPorts"), "override suspend fun releaseTouch()")
        assertTrue(release, release.contains("withContext(Dispatchers.Main) { RemexControlService.releaseTouch() }"))
        val init = body(mirror, "fun initialize(")
        assertTrue(init, init.contains("if (!on) withContext(Dispatchers.Main) { RemexControlService.releaseTouch() }"))

        val service = source("service/ScreenMirrorService.kt")
        val teardown = body(service, "private fun teardown()")
        assertTrue(teardown, teardown.contains("RemexControlService.releaseTouch()"))
        val reconfigure = body(service, "private fun reconfigure(")
        assertTrue(reconfigure, reconfigure.indexOf("streamSerial++") in 0 until reconfigure.indexOf("RemexControlService.releaseTouch()"))

        val control = source("service/RemexControlService.kt")
        for (signature in listOf("override fun onUnbind(", "override fun onDestroy()")) {
            val member = body(control, signature)
            assertTrue(member, member.contains("liveTouch.abandon()"))
        }
        assertTrue(line(control, "override fun onInterrupt()").contains("liveTouch.release()"))
        val gesture = body(control, "private suspend fun gesture(")
        // A pending lift lands first, and the touch is forgotten only once the other gesture really went out.
        val wait = gesture.indexOf("if (liveTouch.lifting) withTimeoutOrNull(LIFT_WAIT_MS) { while (liveTouch.held)")
        assertTrue(gesture, wait in 0 until gesture.indexOf("dispatchGesture("))
        assertTrue(gesture, gesture.indexOf("if (dispatched) liveTouch.abandon()") > gesture.indexOf("dispatchGesture("))
        assertTrue(gesture, Regex("""liveTouch\.abandon\(\)""").findAll(gesture).count() == 1)
        // Each segment continues the one before; a fresh stroke would cancel the touch the app already sees.
        val (strokes, _) = callAndRest(control, "ContinuedStrokes")
        assertTrue(strokes, strokes.contains("previous.continueStroke(pathOf(segment), 0, segment.durationMs, willContinue)"))
        assertTrue(strokes, strokes.contains("GestureDescription.StrokeDescription(pathOf(segment), 0, segment.durationMs, willContinue)"))
        assertTrue(strokes, strokes.contains("report = { token, completed -> liveTouch.onSegmentDone(token, completed) }"))
        val perform = body(control, "suspend fun perform(command: ControlCommand)")
        assertTrue(perform, perform.contains("is ControlCommand.Touch -> service.touch(command)"))
    }

    @Test
    fun inputConsumer_runsOnMain_coalescesScrolls_andStopsWithTheShare() {
        val service = source("service/ScreenMirrorService.kt")
        assertTrue(service.contains("CoroutineScope(SupervisorJob() + Dispatchers.Main"))
        val consume = body(service, "private suspend fun consumeInputs(")
        assertTrue(consume, consume.contains("coalesceQueued("))
        // Without taken() the admission count never falls and every non-lift input is refused after 64.
        assertTrue(consume, consume.contains("inputAdmission.taken("))
        assertTrue(consume, consume.contains("isStaleAt("))
        val teardown = body(service, "private fun teardown()")
        assertTrue(teardown, teardown.contains("inputScope.cancel()"))
        val uplinkText = body(service, "private fun onUplinkText(")
        assertTrue(uplinkText, uplinkText.contains("is PhoneScreenInbound.Input"))
        // Never on the OkHttp reader thread: the uplink callback only queues.
        assertTrue(uplinkText, uplinkText.contains("inputs.trySend("))
        // The channel is UNLIMITED so a lift is never dropped; admit() is the only cap.
        assertTrue(uplinkText, uplinkText.contains("inputAdmission.admit(inbound)"))
        assertTrue(uplinkText, !uplinkText.contains("onControlInput"))
    }

    @Test
    fun encoderRebuild_keepsThePcsTunedBitrateCap() {
        val encoder = source("service/ScreenMirrorEncoder.kt")
        val tune = body(encoder, "fun tune(fps: Int, bitrateKbps: Int)")
        assertTrue(tune, tune.contains("bitrateCapKbps = bitrateKbps"))
        val open = body(encoder, "private fun open(c: MirrorStreamConfig)")
        assertTrue(open, open.contains("encoderFormatSpec(c, bitrateCapKbps)"))
    }

    private companion object {
        const val HOST = "ControlOptInHost.kt"
    }
}
