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
        assertTrue(show, show.contains("buildNotification(plan?.pcName.orEmpty(), control)"))
        assertTrue(show, show.contains(".notify(NOTIFICATION_ID,"))
        val build = body(service, "private fun buildNotification(")
        assertTrue(build, build.contains("if (control) getString(R.string.screen_share_control_notification_title)"))
    }

    @Test
    fun settingsSwitch_goesThroughTheDisclosure() {
        val tab = source("ui/screens/ScreenSharingSettingsTab.kt")
        assertTrue(tab.contains("if (BuildConfig.CONTROL_ENABLED)"))
        assertTrue(tab.contains("ControlOptIn.onSwitch("))
        assertTrue(tab.contains("ControlOptIn.onDisclosure(accepted = true)"))
        assertTrue(tab.contains("ControlOptIn.onDisclosure(accepted = false)"))
        // The switch writes nothing itself; only an OptInStep does.
        val apply = body(tab, "fun applyOptIn(")
        val setOn = apply.substringAfter("OptInStep.SET_ON_THEN_OPEN_SETTINGS ->").substringBefore("OptInStep.SET_OFF")
        assertTrue(setOn, setOn.indexOf("setPcMayControl(true)") in 0 until setOn.indexOf("openAccessibilitySettings("))
        val switchRow = tab.substringAfter("R.string.screen_control_title").substringBefore("}\n")
        assertTrue(switchRow, !switchRow.contains("setPcMayControl"))

        val disclosure = source("ui/screens/ControlDisclosureScreen.kt")
        assertTrue(disclosure.contains("Settings.ACTION_ACCESSIBILITY_SETTINGS"))
        assertTrue(disclosure.contains("PackageInstaller.PACKAGE_SOURCE_STORE"))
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
    fun inputConsumer_runsOnMain_coalescesScrolls_andStopsWithTheShare() {
        val service = source("service/ScreenMirrorService.kt")
        assertTrue(service.contains("CoroutineScope(SupervisorJob() + Dispatchers.Main"))
        val consume = body(service, "private suspend fun consumeInputs(")
        assertTrue(consume, consume.contains("coalesceScrolls("))
        val teardown = body(service, "private fun teardown()")
        assertTrue(teardown, teardown.contains("inputScope.cancel()"))
        val uplinkText = body(service, "private fun onUplinkText(")
        assertTrue(uplinkText, uplinkText.contains("is PhoneScreenInbound.Input"))
        // Never on the OkHttp reader thread: the uplink callback only queues.
        assertTrue(uplinkText, uplinkText.contains("inputs.trySend("))
        assertTrue(uplinkText, !uplinkText.contains("onControlInput"))
    }
}
