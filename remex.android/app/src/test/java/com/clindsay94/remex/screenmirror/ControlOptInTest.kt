package com.clindsay94.remex.screenmirror

import org.junit.Assert.assertEquals
import org.junit.Test

class ControlOptInTest {
    @Test
    fun decline_leavesSwitchOff() {
        assertEquals(OptInStep.SHOW_DISCLOSURE, ControlOptIn.onSwitch(requestedOn = true))
        assertEquals(OptInStep.SET_OFF, ControlOptIn.onDisclosure(accepted = false, serviceEnabled = false))
    }

    @Test
    fun declineFromTurnItOnRow_setsSwitchOff() {
        // The "Turn it on" row shows the disclosure while the switch is already on; declining there turns it off.
        assertEquals(OptInStep.SET_OFF, ControlOptIn.onDisclosure(accepted = false, serviceEnabled = false))
        assertEquals(OptInStep.SET_OFF, ControlOptIn.onDisclosure(accepted = false, serviceEnabled = true))
    }

    @Test
    fun declineThenSwitchAgain_showsDisclosureAgain() {
        ControlOptIn.onSwitch(requestedOn = true)
        ControlOptIn.onDisclosure(accepted = false, serviceEnabled = false)
        assertEquals(OptInStep.SHOW_DISCLOSURE, ControlOptIn.onSwitch(requestedOn = true))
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
    fun switchOn_neverSetsOnWithoutTheDisclosure() {
        // The service may have been enabled by hand, or app data cleared: turning on is consent only via the disclosure.
        assertEquals(OptInStep.SHOW_DISCLOSURE, ControlOptIn.onSwitch(requestedOn = true))
    }

    @Test
    fun switchOff_needsNoDisclosure() {
        assertEquals(OptInStep.SET_OFF, ControlOptIn.onSwitch(requestedOn = false))
    }
}
