package com.clindsay94.remex.screenmirror

import com.clindsay94.remex.BuildConfig
import java.io.File
import javax.xml.parsers.DocumentBuilderFactory
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.w3c.dom.Element

/** `-Premex.control=false` must ship an APK with no accessibility service; verify.ps1 runs this class both ways. */
class ControlBuildSwitchTest {
    private val ns = "http://schemas.android.com/apk/res/android"
    private val controlOn =
        System.getProperty("remex.control")?.toBooleanStrict()
            ?: error("remex.control is not set; app/build.gradle.kts passes it to unit tests")

    private val mergedManifest: File by lazy {
        File(
            System.getProperty("remex.mergedManifest")
                ?: error("remex.mergedManifest is not set; app/build.gradle.kts wires it from SingleArtifact.MERGED_MANIFEST"),
        )
    }

    private fun elements(tag: String): List<Element> {
        val doc = DocumentBuilderFactory.newInstance().apply { isNamespaceAware = true }.newDocumentBuilder().parse(mergedManifest)
        val nodes = doc.getElementsByTagName(tag)
        return (0 until nodes.length).map { nodes.item(it) as Element }
    }

    @Test
    fun mergedManifest_matchesRemexControlProperty() {
        val services = elements("service")
        val names = services.map { it.getAttributeNS(ns, "name") }
        assertTrue("$names", "com.clindsay94.remex.service.ScreenMirrorService" in names)

        val accessibility =
            services
                .filter { it.getAttributeNS(ns, "permission") == "android.permission.BIND_ACCESSIBILITY_SERVICE" }
                .map { it.getAttributeNS(ns, "name") }
        val expected = if (controlOn) listOf("com.clindsay94.remex.service.RemexControlService") else emptyList()
        assertEquals("remex.control=$controlOn", expected, accessibility)

        // Not just unprotected: the class and the binding action must be gone from the off build entirely.
        val serviceAction = "android.accessibilityservice.AccessibilityService"
        val actions = elements("action").map { it.getAttributeNS(ns, "name") }
        assertTrue("$actions", actions.isNotEmpty())
        assertEquals(controlOn, serviceAction in actions)
        assertEquals(controlOn, "RemexControlService" in mergedManifest.readText())
    }

    /**
     * verify.ps1 sets REMEX_EXPECT_CONTROL for its control-off run. If -Premex.control=false stopped reaching the
     * build, the test above would quietly check the default build instead; this one notices.
     */
    @Test
    fun buildFlag_matchesWhatTheRunAskedFor() {
        val asked = System.getenv("REMEX_EXPECT_CONTROL") ?: return
        val expected = asked.toBooleanStrict()
        assertEquals("REMEX_EXPECT_CONTROL=$asked but BuildConfig.CONTROL_ENABLED disagrees", expected, BuildConfig.CONTROL_ENABLED)
        assertEquals("REMEX_EXPECT_CONTROL=$asked but remex.control disagrees", expected, controlOn)
        println("remex-control-check: expected=$expected build=${BuildConfig.CONTROL_ENABLED}")
    }

    @Test
    fun capabilities_falseWhenBuildOff() {
        assertEquals(controlOn, BuildConfig.CONTROL_ENABLED)
        assertEquals(
            MirrorCapabilities(control = controlOn, typing = controlOn),
            mirrorCapabilities(BuildConfig.CONTROL_ENABLED, pcMayControl = true, serviceConnected = true, CapturedScope.SCREEN),
        )

        assertEquals(MirrorCapabilities.NONE, mirrorCapabilities(false, pcMayControl = true, serviceConnected = true, CapturedScope.SCREEN))
        assertEquals(MirrorCapabilities.NONE, mirrorCapabilities(true, pcMayControl = false, serviceConnected = true, CapturedScope.SCREEN))
        assertEquals(MirrorCapabilities.NONE, mirrorCapabilities(true, pcMayControl = true, serviceConnected = false, CapturedScope.SCREEN))
        assertEquals(MirrorCapabilities.NONE, mirrorCapabilities(true, pcMayControl = true, serviceConnected = true, CapturedScope.APP))
        assertEquals(
            MirrorCapabilities(control = true, typing = true),
            mirrorCapabilities(true, pcMayControl = true, serviceConnected = true, CapturedScope.SCREEN),
        )
    }
}
