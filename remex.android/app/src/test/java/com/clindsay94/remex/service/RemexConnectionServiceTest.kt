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
}
