package com.clindsay94.remex.screenmirror

import com.clindsay94.remex.service.RemexControlService
import java.io.File
import javax.xml.parsers.DocumentBuilderFactory
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.w3c.dom.Element

/** The PC-control accessibility service may move fingers and type, and must never read the screen or a field. */
class ControlServiceConfigTest {
    private val ns = "http://schemas.android.com/apk/res/android"

    private fun moduleFile(path: String): File =
        listOf(File(path), File("app/$path")).firstOrNull { it.isFile } ?: error("$path not found")

    private fun parse(file: File) =
        DocumentBuilderFactory.newInstance().apply { isNamespaceAware = true }.newDocumentBuilder().parse(file)

    private val config: Element by lazy { parse(moduleFile("src/main/res/xml/remex_control_service.xml")).documentElement }

    private fun configAttributes(): Map<String, String> {
        val attrs = config.attributes
        return (0 until attrs.length)
            .map { attrs.item(it) }
            .filter { it.namespaceURI == ns }
            .associate { it.localName to it.nodeValue }
    }

    @Test
    fun config_doesNotRequestWindowContent() {
        assertEquals("accessibility-service", config.tagName)
        assertTrue("expected attributes on the config", configAttributes().isNotEmpty())
        assertTrue(configAttributes().toString(), "canRetrieveWindowContent" !in configAttributes())
        assertTrue(config.childNodes.length == 0 || (0 until config.childNodes.length).none { config.childNodes.item(it) is Element })
    }

    @Test
    fun config_gesturesAndInputMethodFlagOnly() {
        val attrs = configAttributes()
        assertEquals(mapOf("canPerformGestures" to "true"), attrs.filterKeys { it.startsWith("can") })
        assertEquals(listOf("flagInputMethodEditor"), attrs["accessibilityFlags"]?.split('|')?.map { it.trim() })
    }

    @Test
    fun config_isNotAccessibilityTool() {
        assertEquals("false", configAttributes()["isAccessibilityTool"])
    }

    @Test
    fun config_requestsNoEventTypes() {
        val attrs = configAttributes()
        assertTrue(attrs.toString(), attrs.isNotEmpty())
        assertTrue(attrs.toString(), "accessibilityEventTypes" !in attrs)
        assertTrue(attrs.toString(), "packageNames" !in attrs)
    }

    private fun englishString(name: String): String {
        val nodes = parse(moduleFile("src/main/res/values/strings.xml")).getElementsByTagName("string")
        return (0 until nodes.length).map { nodes.item(it) as Element }.single { it.getAttribute("name") == name }.textContent
    }

    @Test
    fun service_statesItsPurposeInSettings() {
        // Play reviews this text, and it is what Android's Accessibility settings show before anyone turns it on.
        assertEquals("@string/remex_control_service_description", configAttributes()["description"])
        assertEquals("@string/remex_control_service_summary", configAttributes()["summary"])
        val description = englishString("remex_control_service_description")
        val disclosure = englishString("screen_control_disclosure_does") + " " + englishString("screen_control_disclosure_never")
        // The subject is named: screen sharing does send the screen, so "RemEx shares no data" would be false.
        val shared =
            listOf(
                "accessibility service",
                "paired PC",
                "whole screen",
                "The accessibility service does not read your screen or other apps, and does not collect or share any data.",
            )
        val promises =
            mapOf(
                description to shared + listOf(
                    "Back, Home, Recents, the app list, notifications and lock",
                    "only through screen sharing, which you start and stop yourself",
                ),
                disclosure to shared + "use system buttons like Back and Home",
            )
        for ((text, said) in promises) {
            for (promise in said) assertTrue("should say \"$promise\": $text", text.contains(promise))
        }
        // Play's disclosure must say the app uses the Accessibility API, by that name.
        assertTrue(disclosure, disclosure.startsWith("RemEx uses an Android accessibility service"))

        val nodes = parse(moduleFile("src/main/AndroidManifest.xml")).getElementsByTagName("service")
        val control = (0 until nodes.length).map { nodes.item(it) as Element }
            .single { it.getAttributeNS(ns, "name") == ".service.RemexControlService" }
        assertEquals("@string/remex_control_service_label", control.getAttributeNS(ns, "label"))
        assertTrue(englishString("remex_control_service_label").isNotBlank())
    }

    @Test
    fun manifest_serviceNeedsBindAccessibilityPermission() {
        val doc = parse(moduleFile("src/main/AndroidManifest.xml"))
        val nodes = doc.getElementsByTagName("service")
        val services = (0 until nodes.length).map { nodes.item(it) as Element }
        assertTrue("expected services in the manifest", services.isNotEmpty())
        val control = services.single { it.getAttributeNS(ns, "name") == ".service.RemexControlService" }

        assertEquals("android.permission.BIND_ACCESSIBILITY_SERVICE", control.getAttributeNS(ns, "permission"))
        assertEquals("false", control.getAttributeNS(ns, "exported"))
        val actions = control.getElementsByTagName("action")
        assertEquals(1, actions.length)
        assertEquals(
            "android.accessibilityservice.AccessibilityService",
            (actions.item(0) as Element).getAttributeNS(ns, "name"),
        )
        val meta = control.getElementsByTagName("meta-data").item(0) as Element
        assertEquals("android.accessibilityservice", meta.getAttributeNS(ns, "name"))
        assertEquals("@xml/remex_control_service", meta.getAttributeNS(ns, "resource"))
    }

    @Test
    fun staleInstanceUnbinding_leavesTheLiveOneConnected() {
        val connect = RemexControlService::class.java.getDeclaredMethod("onServiceConnected").apply { isAccessible = true }
        val old = RemexControlService()
        val live = RemexControlService()
        try {
            connect.invoke(old)
            connect.invoke(live)
            assertTrue(RemexControlService.connected.value)

            // Android can tear the old instance down after the new one has bound.
            old.onDestroy()
            assertTrue(RemexControlService.connected.value)

            live.onUnbind(null)
            assertFalse(RemexControlService.connected.value)
        } finally {
            live.onDestroy()
        }
    }

    @Test
    fun source_readsNoScreenOrFieldText() {
        val source = moduleFile("src/main/java/com/clindsay94/remex/service/RemexControlService.kt").readText()
        // Anti-vacuity: this is the service that acts, not an empty or renamed file.
        assertTrue("class RemexControlService" in source)
        assertTrue("dispatchGesture" in source)
        assertTrue("commitText" in source)

        val banned =
            listOf(
                "getSurroundingText", "surroundingText",
                "findFocus",
                "getRootInActiveWindow", "rootInActiveWindow",
                "getWindows", "windowsOnAllDisplays",
                "AccessibilityNodeInfo",
                "getText(", "getSelectedText", "selectedText",
                "getExtractedText", "extractedText",
                "getTextBeforeCursor", "getTextAfterCursor",
                // Event types or window content requested at runtime would bypass the config checks above.
                "serviceInfo", "setServiceInfo", "ServiceInfo",
            )
        for (word in banned) assertTrue("RemexControlService must not use $word", word !in source)
        assertTrue("RemexControlService must not read windows", Regex("""\.windows\b""").find(source) == null)
        assertTrue("RemexControlService must not read event text", Regex("""\bevent\??\.\w*[Tt]ext\b""").find(source) == null)
    }
}
