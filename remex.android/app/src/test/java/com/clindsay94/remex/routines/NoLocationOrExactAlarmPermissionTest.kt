package com.clindsay94.remex.routines

import java.io.File
import javax.xml.parsers.DocumentBuilderFactory
import org.junit.Assert.assertEquals
import org.junit.Test
import org.w3c.dom.Element

/**
 * Routines add no Play-policy-sensitive surface (spec §9 T16; RemEx-pp0rt.5): no location
 * permission (home detection reads network facts, never SSID or location), no exact alarms, and no
 * new foreground-service type (the runner is expedited WorkManager work). Plus the one routine
 * component this slice adds stays unexported (T1).
 */
class NoLocationOrExactAlarmPermissionTest {
    private val android = "http://schemas.android.com/apk/res/android"

    private val manifest =
        DocumentBuilderFactory.newInstance()
            .apply { isNamespaceAware = true }
            .newDocumentBuilder()
            .parse(listOf(File("src/main/AndroidManifest.xml"), File("app/src/main/AndroidManifest.xml")).first { it.isFile })

    private fun elements(tag: String): List<Element> {
        val nodes = manifest.getElementsByTagName(tag)
        return (0 until nodes.length).map { nodes.item(it) as Element }
    }

    @Test
    fun `no location or exact-alarm permission is requested`() {
        val forbidden =
            setOf(
                "android.permission.ACCESS_FINE_LOCATION",
                "android.permission.ACCESS_COARSE_LOCATION",
                "android.permission.ACCESS_BACKGROUND_LOCATION",
                "android.permission.SCHEDULE_EXACT_ALARM",
                "android.permission.USE_EXACT_ALARM",
                "android.permission.FOREGROUND_SERVICE_LOCATION",
            )
        val requested = elements("uses-permission").map { it.getAttributeNS(android, "name") }.toSet()
        assertEquals(emptySet<String>(), requested intersect forbidden)
    }

    @Test
    fun `S3 home presence adds only normal permissions and no foreground-service permission`() {
        val requested = elements("uses-permission").map { it.getAttributeNS(android, "name") }.toSet()
        assertEquals(true, "android.permission.RECEIVE_BOOT_COMPLETED" in requested)
        val fgs = requested.filter { it.startsWith("android.permission.FOREGROUND_SERVICE_") }.toSet()
        // MEDIA_PROJECTION is the screen share's (RemEx-lycq5), not a routine's.
        assertEquals(
            setOf("android.permission.FOREGROUND_SERVICE_CONNECTED_DEVICE", "android.permission.FOREGROUND_SERVICE_MEDIA_PROJECTION"),
            fgs,
        )
        assertEquals(false, requested.any { it.contains("LOCATION") })
    }

    @Test
    fun `the only foreground-service types are the connection service's and the screen share's`() {
        val types =
            elements("service")
                .filter { it.getAttributeNS(android, "foregroundServiceType").isNotEmpty() }
                .associate { it.getAttributeNS(android, "name") to it.getAttributeNS(android, "foregroundServiceType") }
        assertEquals(
            mapOf(".service.RemexConnectionService" to "connectedDevice", ".service.ScreenMirrorService" to "mediaProjection"),
            types,
        )
    }

    @Test
    fun `the routine notification receiver is not exported`() {
        val receiver = elements("receiver").single { it.getAttributeNS(android, "name") == ".routines.RoutineNotificationActionReceiver" }
        assertEquals("false", receiver.getAttributeNS(android, "exported"))
    }
}
