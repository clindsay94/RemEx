package com.clindsay94.remex.ui.screens

import com.clindsay94.remex.screenmirror.MirrorState
import com.clindsay94.remex.screenmirror.MirrorStopReason

/** What the PC card offers for screen sharing (RemEx-lycq5, plan B-T7). */
enum class HomeScreenShareMode {
    HIDDEN,

    /** "Show this phone on PC". */
    OFFER,

    /** A request is waiting on the consent step; the button is shown but disabled. */
    WAITING,

    /** "Sharing screen" with Stop. */
    SHARING,
}

/** Why the last share ended, for the reasons worth a line on the card. */
enum class ScreenShareEnded {
    LOCKED,
    BATTERY,
    HOT,
    DISCONNECTED,
}

data class HomeScreenShare(val mode: HomeScreenShareMode, val ended: ScreenShareEnded?) {
    companion object {
        val Hidden = HomeScreenShare(HomeScreenShareMode.HIDDEN, null)
    }
}

object HomeScreenShareLogic {
    fun of(isConnected: Boolean, needsPairing: Boolean, state: MirrorState): HomeScreenShare {
        if (!isConnected || needsPairing) return HomeScreenShare.Hidden
        return when (state) {
            is MirrorState.Idle -> HomeScreenShare(HomeScreenShareMode.OFFER, ended(state.lastStop))
            is MirrorState.AwaitingConsent -> HomeScreenShare(HomeScreenShareMode.WAITING, null)
            is MirrorState.Starting, is MirrorState.Live -> HomeScreenShare(HomeScreenShareMode.SHARING, null)
        }
    }

    private fun ended(reason: MirrorStopReason?): ScreenShareEnded? =
        when (reason) {
            MirrorStopReason.LOCKED -> ScreenShareEnded.LOCKED
            MirrorStopReason.BATTERY -> ScreenShareEnded.BATTERY
            MirrorStopReason.THERMAL -> ScreenShareEnded.HOT
            MirrorStopReason.DISCONNECTED -> ScreenShareEnded.DISCONNECTED
            else -> null
        }
}
