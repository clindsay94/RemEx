package com.clindsay94.remex.ui.screens

import com.clindsay94.remex.screenmirror.MirrorPreset
import com.clindsay94.remex.screenmirror.MirrorState
import com.clindsay94.remex.screenmirror.MirrorStopReason
import com.clindsay94.remex.screenmirror.MirrorStreamConfig
import com.clindsay94.remex.screenmirror.PhoneScreenInbound
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class HomeScreenShareStateTest {
    private val live = MirrorState.Live("s1", MirrorStreamConfig(1280, 720, 30, 4000, MirrorPreset.BALANCED))
    private val request = PhoneScreenInbound.Request("r1", null, "tok", "Desk", false, 30, 1280, 4000)

    @Test
    fun live_showsSharingWithStop() {
        val share = HomeScreenShareLogic.of(isConnected = true, needsPairing = false, state = live)
        assertEquals(HomeScreenShareMode.SHARING, share.mode)
        assertNull(share.ended)
        assertEquals(HomeScreenShareMode.SHARING, HomeScreenShareLogic.of(true, false, MirrorState.Starting("s1")).mode)
    }

    @Test
    fun notConnected_hidesButton() {
        assertEquals(HomeScreenShareMode.HIDDEN, HomeScreenShareLogic.of(false, false, MirrorState.Idle(null)).mode)
        assertEquals(HomeScreenShareMode.HIDDEN, HomeScreenShareLogic.of(true, needsPairing = true, state = MirrorState.Idle(null)).mode)
    }

    @Test
    fun idleConnected_offersTheButton() {
        assertEquals(HomeScreenShareMode.OFFER, HomeScreenShareLogic.of(true, false, MirrorState.Idle(null)).mode)
        assertEquals(HomeScreenShareMode.WAITING, HomeScreenShareLogic.of(true, false, MirrorState.AwaitingConsent(request, false)).mode)
    }

    @Test
    fun endedReasons_mapToTheirNotice_othersSayNothing() {
        fun ended(reason: MirrorStopReason) = HomeScreenShareLogic.of(true, false, MirrorState.Idle(reason)).ended
        assertEquals(ScreenShareEnded.LOCKED, ended(MirrorStopReason.LOCKED))
        assertEquals(ScreenShareEnded.BATTERY, ended(MirrorStopReason.BATTERY))
        assertEquals(ScreenShareEnded.HOT, ended(MirrorStopReason.THERMAL))
        assertEquals(ScreenShareEnded.DISCONNECTED, ended(MirrorStopReason.DISCONNECTED))
        assertNull(ended(MirrorStopReason.USER))
        assertNull(ended(MirrorStopReason.PC))
    }
}
