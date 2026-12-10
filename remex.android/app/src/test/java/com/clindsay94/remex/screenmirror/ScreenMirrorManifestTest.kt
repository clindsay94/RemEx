package com.clindsay94.remex.screenmirror

import java.io.File
import javax.xml.parsers.DocumentBuilderFactory
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.w3c.dom.Element

/** Spec §4: the mirror runs in its own mediaProjection foreground service that no other app can start. */
class ScreenMirrorManifestTest {
    private val ns = "http://schemas.android.com/apk/res/android"
    private val manifest: File =
        listOf(File("src/main/AndroidManifest.xml"), File("app/src/main/AndroidManifest.xml")).firstOrNull { it.isFile }
            ?: error("AndroidManifest.xml not found")

    private val doc by lazy {
        DocumentBuilderFactory.newInstance().apply { isNamespaceAware = true }.newDocumentBuilder().parse(manifest)
    }

    private fun elements(tag: String): List<Element> {
        val nodes = doc.getElementsByTagName(tag)
        return (0 until nodes.length).map { nodes.item(it) as Element }
    }

    @Test
    fun service_isMediaProjectionType_notExported() {
        val services = elements("service")
        assertTrue("expected services in the manifest", services.isNotEmpty())
        val mirror = services.single { it.getAttributeNS(ns, "name") == ".service.ScreenMirrorService" }

        assertEquals("mediaProjection", mirror.getAttributeNS(ns, "foregroundServiceType"))
        assertEquals("false", mirror.getAttributeNS(ns, "exported"))
    }

    @Test
    fun permission_declared() {
        val permissions = elements("uses-permission").map { it.getAttributeNS(ns, "name") }
        assertTrue("expected permissions in the manifest", permissions.isNotEmpty())

        assertTrue(permissions.contains("android.permission.FOREGROUND_SERVICE_MEDIA_PROJECTION"))
    }
}
