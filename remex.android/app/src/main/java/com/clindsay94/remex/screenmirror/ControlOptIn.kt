package com.clindsay94.remex.screenmirror

enum class OptInStep { SHOW_DISCLOSURE, SET_ON, SET_ON_THEN_OPEN_SETTINGS, SET_OFF }

/**
 * "Let your PC control this phone". Play requires the disclosure, and a tap to accept it, before control is on and
 * before the app sends anyone to Accessibility settings; the `screen_pc_may_control` key is the only record of that
 * acceptance, so every turn-on goes through the disclosure, even with the service already enabled.
 */
object ControlOptIn {
    fun onSwitch(requestedOn: Boolean): OptInStep = if (requestedOn) OptInStep.SHOW_DISCLOSURE else OptInStep.SET_OFF

    // A decline turns control off on every path, including the "Turn it on" row where the switch is already on.
    fun onDisclosure(accepted: Boolean, serviceEnabled: Boolean): OptInStep =
        when {
            !accepted -> OptInStep.SET_OFF
            serviceEnabled -> OptInStep.SET_ON
            else -> OptInStep.SET_ON_THEN_OPEN_SETTINGS
        }
}
