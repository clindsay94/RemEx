package com.clindsay94.remex.screenmirror

enum class OptInStep { SHOW_DISCLOSURE, SET_ON, SET_ON_THEN_OPEN_SETTINGS, SET_OFF }

/**
 * "Let your PC control this phone". Play requires the disclosure, and a tap to accept it, before control is on and
 * before the app sends anyone to Accessibility settings. Agreeing records `screen_pc_control_consented` (Connor:
 * show it once, then remember), so later turn-ons skip it; a decline records nothing and clearing app data resets it.
 */
object ControlOptIn {
    fun onSwitch(requestedOn: Boolean, consented: Boolean, serviceEnabled: Boolean): OptInStep =
        when {
            !requestedOn -> OptInStep.SET_OFF
            !consented -> OptInStep.SHOW_DISCLOSURE
            else -> onDisclosure(accepted = true, serviceEnabled)
        }

    // A decline turns control off on every path, including the "Turn it on" row where the switch is already on.
    fun onDisclosure(accepted: Boolean, serviceEnabled: Boolean): OptInStep =
        when {
            !accepted -> OptInStep.SET_OFF
            serviceEnabled -> OptInStep.SET_ON
            else -> OptInStep.SET_ON_THEN_OPEN_SETTINGS
        }
}
