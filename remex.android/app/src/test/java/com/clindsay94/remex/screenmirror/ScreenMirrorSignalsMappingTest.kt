package com.clindsay94.remex.screenmirror

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ScreenMirrorSignalsMappingTest {
    private val ports = FakeMirrorPorts()
    private val controller = ports.controller()

    private fun goLive() {
        controller.onMessage(FakeMirrorPorts.requestJson())
        assertTrue(controller.onConsentResult("r1", granted = true))
        controller.onCaptureStarted(MirrorStreamConfig(1280, 720, 30, 4000, MirrorPreset.BALANCED))
        assertTrue(controller.state.value is MirrorState.Live)
    }

    private fun apply(call: MirrorCall?) {
        MirrorSignalMapping.apply(call ?: error("no call"), controller, ports.capture)
    }

    @Test
    fun thermalStatus_mapsToControllerCall() {
        assertEquals(MirrorCall.Thermal(MirrorThermal.SEVERE), MirrorSignalMapping.thermal(MirrorThermal.SEVERE))
        assertNull(MirrorSignalMapping.thermal(-1))
        assertNull(MirrorSignalMapping.thermal(MirrorThermal.SHUTDOWN + 1))

        goLive()
        apply(MirrorSignalMapping.thermal(MirrorThermal.SEVERE))
        assertEquals(listOf(MirrorPreset.BATTERY), ports.capture.stepDowns)
        assertTrue(controller.state.value is MirrorState.Live)

        apply(MirrorSignalMapping.thermal(MirrorThermal.CRITICAL))
        assertEquals(MirrorState.Idle(MirrorStopReason.THERMAL), controller.state.value)
    }

    @Test
    fun batteryExtras_mapToPercentAndCharging() {
        assertEquals(MirrorCall.Battery(50, charging = false), MirrorSignalMapping.battery(level = 50, scale = 100, status = 3, plugged = 0))
        assertEquals(MirrorCall.Battery(25, charging = true), MirrorSignalMapping.battery(level = 1, scale = 4, status = 3, plugged = 1))
        assertEquals(MirrorCall.Battery(90, charging = true), MirrorSignalMapping.battery(level = 90, scale = 100, status = 2, plugged = 0))
        assertEquals(MirrorCall.Battery(100, charging = true), MirrorSignalMapping.battery(level = 100, scale = 100, status = 5, plugged = 0))
        assertNull(MirrorSignalMapping.battery(level = -1, scale = 100, status = 3, plugged = 0))
        assertNull(MirrorSignalMapping.battery(level = 50, scale = 0, status = 3, plugged = 0))
    }

    @Test
    fun batteryAtFive_unplugged_stopsThroughApply() {
        goLive()
        apply(MirrorSignalMapping.battery(level = 5, scale = 100, status = 3, plugged = 0))
        assertEquals(MirrorState.Idle(MirrorStopReason.BATTERY), controller.state.value)
    }

    @Test
    fun connectionLost_mapsToDisconnect() {
        assertNull(MirrorSignalMapping.connection(connected = true))
        goLive()
        apply(MirrorSignalMapping.connection(connected = false))
        assertEquals(MirrorState.Idle(MirrorStopReason.DISCONNECTED), controller.state.value)
    }

    @Test
    fun lockSignal_stopsWithLocked() {
        goLive()
        apply(MirrorCall.LockedOrScreenOff)
        assertEquals(MirrorState.Idle(MirrorStopReason.LOCKED), controller.state.value)
    }

    @Test
    fun keyguardLocked_stopsWithLocked_evenWithTheScreenOn() {
        assertNull(MirrorSignalMapping.keyguard(locked = false))
        assertEquals(MirrorCall.LockedOrScreenOff, MirrorSignalMapping.keyguard(locked = true))

        goLive()
        apply(MirrorSignalMapping.keyguard(locked = true))
        assertEquals(MirrorState.Idle(MirrorStopReason.LOCKED), controller.state.value)
    }

    @Test
    fun threeOverflows_stepDownOnePreset() {
        assertNull(MirrorSignalMapping.overflows(2, MirrorPreset.SHARP))
        assertEquals(MirrorCall.StepDown(MirrorPreset.BALANCED), MirrorSignalMapping.overflows(3, MirrorPreset.SHARP))
        assertEquals(MirrorCall.StepDown(MirrorPreset.BATTERY), MirrorSignalMapping.overflows(4, MirrorPreset.BALANCED))
        assertNull(MirrorSignalMapping.overflows(9, MirrorPreset.BATTERY))
        assertNull(MirrorSignalMapping.overflows(9, null))

        goLive()
        apply(MirrorSignalMapping.overflows(3, MirrorPreset.BALANCED))
        assertEquals(listOf(MirrorPreset.BATTERY), ports.capture.stepDowns)
    }
}
