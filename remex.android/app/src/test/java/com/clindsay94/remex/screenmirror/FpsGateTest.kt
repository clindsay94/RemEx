package com.clindsay94.remex.screenmirror

import com.clindsay94.remex.screenmirror.FpsGate.GateAction
import org.junit.Assert.assertEquals
import org.junit.Test

class FpsGateTest {
    @Test
    fun capAtFull_neverSuspends() {
        val gate = FpsGate(fullFps = 30)
        gate.setCap(30)
        for (t in 0L..2_000L step 33) {
            assertEquals(GateAction.NONE, gate.onFrameEncoded(t))
            assertEquals(GateAction.NONE, gate.onTick(t + 1))
        }
        gate.setCap(0)
        assertEquals(GateAction.NONE, gate.onFrameEncoded(3_000))
    }

    @Test
    fun capFive_oneFramePer200ms() {
        val gate = FpsGate(fullFps = 30)
        gate.setCap(5)

        assertEquals(GateAction.SUSPEND, gate.onFrameEncoded(0))
        assertEquals(GateAction.NONE, gate.onTick(100))
        assertEquals(GateAction.NONE, gate.onTick(199))
        assertEquals(GateAction.RESUME, gate.onTick(200))
        assertEquals(GateAction.NONE, gate.onTick(210))
        assertEquals(GateAction.SUSPEND, gate.onFrameEncoded(215))
        // A frame already in the pipeline when the gate closed does not move the reopening time.
        assertEquals(GateAction.NONE, gate.onFrameEncoded(220))
        assertEquals(GateAction.NONE, gate.onTick(414))
        assertEquals(GateAction.RESUME, gate.onTick(415))
    }

    @Test
    fun raisingCap_resumesAtOnce() {
        val gate = FpsGate(fullFps = 30)
        gate.setCap(5)
        assertEquals(GateAction.SUSPEND, gate.onFrameEncoded(0))

        gate.setCap(30)

        assertEquals(GateAction.RESUME, gate.onTick(1))
        assertEquals(GateAction.NONE, gate.onFrameEncoded(2))
        assertEquals(GateAction.NONE, gate.onTick(3))
    }
}
