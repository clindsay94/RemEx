package com.clindsay94.remex.screenmirror

import org.junit.Assert.assertEquals
import org.junit.Test

class ControlOptInTest {
    @Test
    fun firstTurnOn_showsTheDisclosure_whateverTheServiceState() {
        // The service may have been enabled by hand, or app data cleared: only the disclosure records consent.
        assertEquals(OptInStep.SHOW_DISCLOSURE, ControlOptIn.onSwitch(requestedOn = true, consented = false, serviceEnabled = false))
        assertEquals(OptInStep.SHOW_DISCLOSURE, ControlOptIn.onSwitch(requestedOn = true, consented = false, serviceEnabled = true))
    }

    @Test
    fun agreedBefore_serviceOn_setsOnWithoutTheDisclosure() {
        assertEquals(OptInStep.SET_ON, ControlOptIn.onSwitch(requestedOn = true, consented = true, serviceEnabled = true))
    }

    @Test
    fun agreedBefore_serviceOff_goesStraightToAccessibilitySettings() {
        assertEquals(
            OptInStep.SET_ON_THEN_OPEN_SETTINGS,
            ControlOptIn.onSwitch(requestedOn = true, consented = true, serviceEnabled = false),
        )
    }

    @Test
    fun decline_leavesSwitchOff_andTheNextTurnOnShowsTheDisclosureAgain() {
        assertEquals(OptInStep.SET_OFF, ControlOptIn.onDisclosure(accepted = false, serviceEnabled = false))
        assertEquals(OptInStep.SET_OFF, ControlOptIn.onDisclosure(accepted = false, serviceEnabled = true))
        // A decline records no consent, so the caller still passes consented = false.
        assertEquals(OptInStep.SHOW_DISCLOSURE, ControlOptIn.onSwitch(requestedOn = true, consented = false, serviceEnabled = false))
    }

    @Test
    fun accept_setsOn_thenOpensSettings() {
        assertEquals(OptInStep.SET_ON_THEN_OPEN_SETTINGS, ControlOptIn.onDisclosure(accepted = true, serviceEnabled = false))
    }

    @Test
    fun acceptWithServiceAlreadyOn_setsOnWithoutOpeningSettings() {
        assertEquals(OptInStep.SET_ON, ControlOptIn.onDisclosure(accepted = true, serviceEnabled = true))
    }

    @Test
    fun switchOff_needsNoDisclosure() {
        for (consented in listOf(false, true)) {
            for (serviceEnabled in listOf(false, true)) {
                assertEquals(OptInStep.SET_OFF, ControlOptIn.onSwitch(requestedOn = false, consented, serviceEnabled))
            }
        }
    }
}
