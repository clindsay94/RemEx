package com.clindsay94.remex.service

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * A sticky restart of the keepalive must stop itself when there is nothing to keep alive
 * (RemEx-ctcxv.17), instead of showing "Connecting..." forever.
 */
class RemexConnectionServiceTest {

    @Test
    fun `a saved PC the person did not disconnect from is kept alive`() {
        assertTrue(RemexConnectionService.keepaliveHasWork("192.168.1.10", userDisconnected = false))
    }

    @Test
    fun `a deliberate disconnect stops the keepalive`() {
        assertFalse(RemexConnectionService.keepaliveHasWork("192.168.1.10", userDisconnected = true))
    }

    @Test
    fun `no saved PC stops the keepalive`() {
        assertFalse(RemexConnectionService.keepaliveHasWork("", userDisconnected = false))
        assertFalse(RemexConnectionService.keepaliveHasWork("  ", userDisconnected = false))
    }

    // Source tripwire (house style, see SplashGyroLifecycleTest): without initialize first,
    // awaitUserDisconnected never returns and the monitor never stops a keepalive with no work.
    @Test
    fun `onStartCommand sets the manager up before it starts and monitors the keepalive`() {
        val relative = "src/main/java/com/clindsay94/remex/service/RemexConnectionService.kt"
        val candidates = listOf(java.io.File(relative), java.io.File("app/$relative"))
        val source = candidates.firstOrNull { it.isFile }
        assertTrue("RemexConnectionService.kt not found - tried " + candidates.joinToString { it.path }, source != null)

        val text = source!!.readText().replace(Regex("\\s+"), " ")
        val start = text.indexOf("override fun onStartCommand(")
        val end = text.indexOf("return START_STICKY", start)
        assertTrue("onStartCommand body not found", start >= 0 && end > start)
        val body = text.substring(start, end)

        val init = body.indexOf("RemexClientManager.initialize(applicationContext)")
        assertTrue("onStartCommand must call RemexClientManager.initialize(applicationContext)", init >= 0)
        assertTrue("initialize must come before startForeground", init < body.indexOf("startForeground("))
        val await = body.indexOf("awaitUserDisconnected()")
        assertTrue("the host monitor must await the disconnect flag", await >= 0)
        assertTrue("initialize must come before awaitUserDisconnected", init < await)
        assertTrue(
            "the hostFlow collector must stop on keepaliveHasWork(host, disconnected)",
            Regex("""hostFlow\.collect \{ host -> if \(!keepaliveHasWork\(host, disconnected\)\)""").containsMatchIn(body)
        )
    }
}
