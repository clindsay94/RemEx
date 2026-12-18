package com.clindsay94.remex.screenmirror

import org.junit.Assert.assertEquals
import org.junit.Test

class ControlServiceStatusResolverTest {
    private val pkg = "com.clindsay94.remex"
    private val cls = "com.clindsay94.remex.service.RemexControlService"

    private fun resolve(enabled: String?, connected: Boolean = false) =
        ControlServiceStatusResolver.resolve(connected, enabled, pkg, cls)

    @Test
    fun nullList_isNotEnabled() = assertEquals(ControlServiceStatus.NOT_ENABLED, resolve(null))

    @Test
    fun emptyList_isNotEnabled() = assertEquals(ControlServiceStatus.NOT_ENABLED, resolve(""))

    @Test
    fun otherPackagesOnly_isNotEnabled() =
        assertEquals(ControlServiceStatus.NOT_ENABLED, resolve("com.other/com.other.Svc:org.x/.Y"))

    @Test
    fun exactEntry_isEnabledNotRunning() =
        assertEquals(ControlServiceStatus.ENABLED_NOT_RUNNING, resolve("$pkg/$cls"))

    @Test
    fun shorthandEntry_isEnabledNotRunning() =
        assertEquals(ControlServiceStatus.ENABLED_NOT_RUNNING, resolve("$pkg/.service.RemexControlService"))

    @Test
    fun ourEntryAmongSeveral_isFound() {
        assertEquals(
            ControlServiceStatus.ENABLED_NOT_RUNNING,
            resolve("com.a/.A:$pkg/.service.RemexControlService:com.b/com.b.B"),
        )
        assertEquals(ControlServiceStatus.ENABLED_NOT_RUNNING, resolve("com.a/.A:$pkg/$cls"))
    }

    @Test
    fun differentClassInOurPackage_isNotEnabled() {
        assertEquals(ControlServiceStatus.NOT_ENABLED, resolve("$pkg/$pkg.service.OtherService"))
        assertEquals(ControlServiceStatus.NOT_ENABLED, resolve("$pkg/.service.OtherService"))
    }

    @Test
    fun prefixCollisions_doNotMatch() {
        assertEquals(ControlServiceStatus.NOT_ENABLED, resolve("${pkg}x/$cls"))
        assertEquals(ControlServiceStatus.NOT_ENABLED, resolve("$pkg.debug/$cls"))
        assertEquals(ControlServiceStatus.NOT_ENABLED, resolve("$pkg/${cls}Extra"))
        assertEquals(ControlServiceStatus.NOT_ENABLED, resolve("$pkg/.service.RemexControlServiceExtra"))
    }

    @Test
    fun connected_winsEvenWithoutAListEntry() {
        assertEquals(ControlServiceStatus.CONNECTED, resolve(null, connected = true))
        assertEquals(ControlServiceStatus.CONNECTED, resolve("", connected = true))
        assertEquals(ControlServiceStatus.CONNECTED, resolve("$pkg/$cls", connected = true))
    }

    @Test
    fun enabledAndNotConnected_isEnabledNotRunning() =
        assertEquals(ControlServiceStatus.ENABLED_NOT_RUNNING, resolve("$pkg/$cls", connected = false))
}
