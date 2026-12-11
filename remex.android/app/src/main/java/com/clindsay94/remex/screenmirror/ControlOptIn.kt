package com.clindsay94.remex.screenmirror

enum class OptInStep { NOTHING, SHOW_DISCLOSURE, SET_ON, SET_ON_THEN_OPEN_SETTINGS, SET_OFF }

/**
 * "Let your PC control this phone". Play requires the disclosure, and a tap to accept it, before the app sends anyone
 * to Accessibility settings; the `screen_pc_may_control` key is the only record of that acceptance.
 */
object ControlOptIn {
    fun onSwitch(requestedOn: Boolean, serviceEnabled: Boolean): OptInStep =
        when {
            !requestedOn -> OptInStep.SET_OFF
            serviceEnabled -> OptInStep.SET_ON
            else -> OptInStep.SHOW_DISCLOSURE
        }

    // Declining changes nothing, so the switch stays off and the disclosure shows again next time.
    fun onDisclosure(accepted: Boolean): OptInStep = if (accepted) OptInStep.SET_ON_THEN_OPEN_SETTINGS else OptInStep.NOTHING
}
