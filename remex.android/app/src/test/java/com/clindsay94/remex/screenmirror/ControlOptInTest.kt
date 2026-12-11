package com.clindsay94.remex.screenmirror

import org.junit.Assert.assertEquals
import org.junit.Test

class ControlOptInTest {
    @Test
    fun decline_leavesSwitchOff() {
        assertEquals(OptInStep.SHOW_DISCLOSURE, ControlOptIn.onSwitch(requestedOn = true, serviceEnabled = false))
        assertEquals(OptInStep.NOTHING, ControlOptIn.onDisclosure(accepted = false))
    }

    @Test
    fun declineThenSwitchAgain_showsDisclosureAgain() {
        ControlOptIn.onSwitch(requestedOn = true, serviceEnabled = false)
        ControlOptIn.onDisclosure(accepted = false)
        assertEquals(OptInStep.SHOW_DISCLOSURE, ControlOptIn.onSwitch(requestedOn = true, serviceEnabled = false))
    }

    @Test
    fun accept_setsOn_thenOpensSettings() {
        assertEquals(OptInStep.SET_ON_THEN_OPEN_SETTINGS, ControlOptIn.onDisclosure(accepted = true))
    }

    @Test
    fun switchOff_needsNoDisclosure() {
        assertEquals(OptInStep.SET_OFF, ControlOptIn.onSwitch(requestedOn = false, serviceEnabled = false))
        assertEquals(OptInStep.SET_OFF, ControlOptIn.onSwitch(requestedOn = false, serviceEnabled = true))
    }

    @Test
    fun switchOn_withServiceAlreadyOn_setsOnWithoutSettings() {
        assertEquals(OptInStep.SET_ON, ControlOptIn.onSwitch(requestedOn = true, serviceEnabled = true))
    }
}
