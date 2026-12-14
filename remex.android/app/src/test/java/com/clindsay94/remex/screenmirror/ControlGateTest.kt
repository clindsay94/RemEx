package com.clindsay94.remex.screenmirror

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.async
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class ControlGateTest {
    private val ports = FakeControlPorts()
    private val session = ControlSession("s1", CapturedScope.SCREEN, streamSerial = 4)

    private fun TestScope.gate(buildEnabled: Boolean = true) = ControlGate(buildEnabled, ports) { testScheduler.currentTime }

    private fun input(
        seq: Long,
        kind: InputKind = InputKind.TAP,
        sessionId: String = "s1",
        serial: Long = 4,
        x: Float? = 0.5f,
        y: Float? = 0.5f,
        dy: Float? = null,
        keyName: String? = null,
        text: String? = null,
    ) = PhoneScreenInbound.Input(sessionId, seq, serial, kind, x, y, null, null, null, dy, null, keyName, 0, text)

    private fun text(seq: Long, value: String) = input(seq, InputKind.TEXT, x = null, y = null, text = value)

    private fun scroll(seq: Long, dy: Float, x: Float = 0.5f, y: Float = 0.5f, serial: Long = 4) =
        input(seq, InputKind.SCROLL, serial = serial, x = x, y = y, dy = dy)

    @Test
    fun buildOff_refuses() =
        runTest {
            val gate = gate(buildEnabled = false)
            assertEquals(ControlRefusal.BUILD_OFF, gate.onInput(input(1), session))
            assertEquals(ControlRefusal.BUILD_OFF, gate.onInput(text(2, "a"), session))
            assertTrue(ports.performed.isEmpty())
        }

    @Test
    fun switchTurnedOffBetweenInputs_secondIsDropped() =
        runTest {
            val gate = gate()
            assertNull(gate.onInput(input(1), session))
            ports.mayControl = false
            assertEquals(ControlRefusal.SWITCH_OFF, gate.onInput(input(2), session))
            assertEquals(1, ports.performed.size)
            ports.mayControl = true
            assertNull(gate.onInput(input(3), session))
            assertEquals(2, ports.performed.size)
            assertEquals(3, ports.switchReads)
        }

    @Test
    fun switchTurnedOffWhileTextHeld_isDropped() =
        runTest {
            val gate = gate()
            ports.typing = false
            val held = async { gate.onInput(text(1, "secret"), session) }
            advanceTimeBy(500)
            runCurrent()
            ports.mayControl = false
            ports.typing = true
            advanceTimeBy(200)
            runCurrent()
            assertEquals(ControlRefusal.SWITCH_OFF, held.await())
            assertTrue(ports.performed.isEmpty())
        }

    @Test
    fun controlNotReportedForTheSession_performsNothing() =
        runTest {
            val gate = gate()
            ports.reportedFor = { MirrorCapabilities.NONE }
            assertEquals(ControlRefusal.NOT_OFFERED, gate.onInput(input(1), session))
            assertEquals(ControlRefusal.NOT_OFFERED, gate.onInput(text(2, "a"), session))
            // An extra condition on top of the switch, never instead of it.
            assertEquals(2, ports.switchReads)

            ports.reportedFor = { MirrorCapabilities(control = true, typing = false) }
            assertEquals(ControlRefusal.NOT_OFFERED, gate.onInput(text(3, "a"), session))
            assertEquals(
                ControlRefusal.NOT_OFFERED,
                gate.onInput(input(4, InputKind.KEY, x = null, y = null, keyName = "Enter"), session),
            )
            assertNull(gate.onInput(input(5), session))
            assertEquals(1, ports.performed.size)
            assertTrue(ports.performed.single() is ControlCommand.Gesture)
        }

    @Test
    fun shareStoppedWhileTextHeld_isDropped() =
        runTest {
            val gate = gate()
            ports.typing = false
            val held = async { gate.onInput(text(1, "secret"), session) }
            advanceTimeBy(500)
            runCurrent()
            // The PC stopped the share and started another one.
            ports.reportedFor = { id -> if (id == "s2") MirrorCapabilities(true, true) else MirrorCapabilities.NONE }
            ports.typing = true
            advanceTimeBy(100)
            runCurrent()
            assertEquals(ControlRefusal.NOT_OFFERED, held.await())
            assertTrue(ports.performed.isEmpty())
        }

    @Test
    fun lockedWhileTextHeld_isDropped() =
        runTest {
            val gate = gate()
            ports.typing = false
            val locked = async { gate.onInput(text(1, "secret"), session) }
            advanceTimeBy(500)
            runCurrent()
            ports.locked = true
            ports.typing = true
            advanceTimeBy(100)
            runCurrent()
            assertEquals(ControlRefusal.LOCKED, locked.await())
            assertTrue(ports.performed.isEmpty())
        }

    @Test
    fun serviceOffWhileTextHeld_isDropped() =
        runTest {
            val gate = gate()
            ports.typing = false
            val serviceOff = async { gate.onInput(text(2, "secret"), session) }
            advanceTimeBy(500)
            runCurrent()
            ports.connected = false
            ports.typing = true
            advanceTimeBy(100)
            runCurrent()
            assertEquals(ControlRefusal.SERVICE_OFF, serviceOff.await())
            assertTrue(ports.performed.isEmpty())
        }

    @Test
    fun textAfterTypingTimeout_isRefusedAtOnce() =
        runTest {
            val gate = gate()
            ports.typing = false
            val first = async { gate.onInput(text(1, "a"), session) }
            advanceTimeBy(TYPING_HOLD_MS + 10)
            runCurrent()
            assertEquals(ControlRefusal.UNMAPPABLE, first.await())

            val before = testScheduler.currentTime
            assertEquals(ControlRefusal.UNMAPPABLE, gate.onInput(text(2, "b"), session))
            assertEquals(
                ControlRefusal.UNMAPPABLE,
                gate.onInput(input(3, InputKind.KEY, x = null, y = null, keyName = "Enter"), session),
            )
            assertEquals(before, testScheduler.currentTime)

            // A tap may focus a field, so the next text waits again.
            assertNull(gate.onInput(input(4), session))
            val afterTap = async { gate.onInput(text(5, "c"), session) }
            runCurrent()
            assertFalse(afterTap.isCompleted)
            ports.typing = true
            advanceTimeBy(100)
            runCurrent()
            assertNull(afterTap.await())

            // A field that starts input on its own also ends the refusal.
            ports.typing = false
            val timedOut = async { gate.onInput(text(6, "d"), session) }
            advanceTimeBy(TYPING_HOLD_MS + 10)
            runCurrent()
            assertEquals(ControlRefusal.UNMAPPABLE, timedOut.await())
            ports.typing = true
            assertNull(gate.onInput(text(7, "e"), session))
            assertEquals(ControlCommand.Text("e"), ports.performed.last())
        }

    @Test
    fun tapQueuedBehindHeldText_isNotDelayedPastOneHold() =
        runTest {
            val gate = gate()
            ports.typing = false
            val texts = (1L..10L).map { seq -> async { gate.onInput(text(seq, "k$seq"), session) } }
            val tap = async { gate.onInput(input(11), session) }
            advanceTimeBy(TYPING_HOLD_MS + 100)
            runCurrent()
            assertTrue(tap.isCompleted)
            assertNull(tap.await())
            assertEquals(1, ports.performed.size)
            for (t in texts) assertEquals(ControlRefusal.UNMAPPABLE, t.await())
        }

    @Test
    fun input_whileLocked_isDropped() =
        runTest {
            val gate = gate()
            ports.locked = true
            assertEquals(ControlRefusal.LOCKED, gate.onInput(input(1), session))
            assertEquals(
                ControlRefusal.LOCKED,
                gate.onInput(input(2, InputKind.GLOBAL, x = null, y = null, keyName = "home"), session),
            )
            assertEquals(ControlRefusal.LOCKED, gate.onInput(text(3, "1234"), session))
            assertTrue(ports.performed.isEmpty())
            ports.locked = false
            assertNull(gate.onInput(input(4), session))
            assertEquals(1, ports.performed.size)
        }

    @Test
    fun appScopedSession_refusesControl() =
        runTest {
            val gate = gate()
            val appSession = session.copy(scope = CapturedScope.APP)
            assertEquals(ControlRefusal.APP_SCOPE, gate.onInput(input(1), appSession))
            assertEquals(
                ControlRefusal.APP_SCOPE,
                gate.onInput(input(2, InputKind.GLOBAL, x = null, y = null, keyName = "back"), appSession),
            )
            assertEquals(ControlRefusal.APP_SCOPE, gate.onInput(text(3, "a"), appSession))
            assertTrue(ports.performed.isEmpty())
        }

    @Test
    fun serviceOff_refuses_performsNothing() =
        runTest {
            val gate = gate()
            ports.connected = false
            assertEquals(ControlRefusal.SERVICE_OFF, gate.onInput(input(1), session))
            assertEquals(ControlRefusal.SERVICE_OFF, gate.onInput(text(2, "a"), session))
            assertTrue(ports.performed.isEmpty())
        }

    @Test
    fun staleStreamSerial_isDropped() =
        runTest {
            val gate = gate()
            assertEquals(ControlRefusal.STALE_SERIAL, gate.onInput(input(1, serial = 3), session))
            assertEquals(ControlRefusal.STALE_SERIAL, gate.onInput(input(2, serial = 5), session))
            assertTrue(ports.performed.isEmpty())
            assertNull(gate.onInput(input(3, serial = 4), session))
            assertEquals(1, ports.performed.size)
        }

    @Test
    fun replayedSeq_isDropped() =
        runTest {
            val gate = gate()
            assertNull(gate.onInput(input(5), session))
            assertEquals(ControlRefusal.REPLAYED_SEQ, gate.onInput(input(5), session))
            assertEquals(ControlRefusal.REPLAYED_SEQ, gate.onInput(input(4), session))
            assertNull(gate.onInput(input(6), session))
            assertEquals(2, ports.performed.size)

            // A refused input still uses up its seq.
            ports.locked = true
            assertEquals(ControlRefusal.LOCKED, gate.onInput(input(7), session))
            ports.locked = false
            assertEquals(ControlRefusal.REPLAYED_SEQ, gate.onInput(input(7), session))

            assertEquals(ControlRefusal.WRONG_SESSION, gate.onInput(input(8, sessionId = "other"), session))
            assertEquals(ControlRefusal.WRONG_SESSION, gate.onInput(input(9), null))

            // A new session starts counting again.
            val next = ControlSession("s2", CapturedScope.SCREEN, streamSerial = 4)
            assertNull(gate.onInput(input(1, sessionId = "s2"), next))
            assertEquals(3, ports.performed.size)
        }

    @Test
    fun unmappableInput_isRefused() =
        runTest {
            val gate = gate()
            ports.display = 0 to 0
            assertEquals(ControlRefusal.UNMAPPABLE, gate.onInput(input(1), session))
            assertTrue(ports.performed.isEmpty())
        }

    @Test
    fun secondGesture_waitsForFirstToFinish() =
        runTest {
            val gate = gate()
            val firstDone = CompletableDeferred<Boolean>()
            ports.holdNext = firstDone
            val first = async { gate.onInput(input(1), session) }
            runCurrent()
            assertEquals(1, ports.performed.size)
            val second = async { gate.onInput(input(2, x = 0.1f), session) }
            advanceTimeBy(5_000)
            runCurrent()
            // dispatchGesture would cancel the first gesture, so the second must not start yet.
            assertEquals(1, ports.performed.size)
            assertFalse(second.isCompleted)

            firstDone.complete(true)
            runCurrent()
            assertNull(first.await())
            assertNull(second.await())
            assertEquals(2, ports.performed.size)
            assertEquals(2, ports.finished)
        }

    @Test
    fun scrollBurst_isCoalesced() =
        runTest {
            val burst = listOf(scroll(1, 1f), scroll(2, 1f), scroll(3, 2f), scroll(4, 0.5f))
            val merged = coalesceScrolls(burst)
            assertEquals(1, merged.size)
            assertEquals(4.5f, merged.single().dy!!, 0.0001f)
            assertEquals(4L, merged.single().seq)

            assertEquals(10f, coalesceScrolls(List(5) { scroll(it + 1L, 3f) }).single().dy!!, 0f)
            assertEquals(-10f, coalesceScrolls(List(5) { scroll(it + 1L, -3f) }).single().dy!!, 0f)
            assertTrue(coalesceScrolls(listOf(scroll(1, 1f), scroll(2, -1f))).isEmpty())

            // Only neighbours at the same point and serial merge; anything between them keeps its place.
            val tap = input(3)
            val mixed = coalesceScrolls(listOf(scroll(1, 1f), scroll(2, 1f), tap, scroll(4, 1f), scroll(5, 1f, x = 0.6f)))
            assertEquals(listOf(2L, 3L, 4L, 5L), mixed.map { it.seq })
            assertEquals(2f, mixed[0].dy!!, 0f)
            assertEquals(tap, mixed[1])
            assertEquals(2, coalesceScrolls(listOf(scroll(1, 1f), scroll(2, 1f, serial = 5))).size)
            assertEquals(emptyList<PhoneScreenInbound.Input>(), coalesceScrolls(emptyList()))

            // The burst becomes one gesture, so no swipe cancels the one before it.
            val gate = gate()
            for (each in coalesceScrolls(burst)) assertNull(gate.onInput(each, session))
            assertEquals(1, ports.performed.size)
        }

    @Test
    fun textBeforeInputStarts_isHeldThenCommittedInOrder() =
        runTest {
            val gate = gate()
            ports.typing = false
            val results =
                listOf(
                    async { gate.onInput(text(1, "he"), session) },
                    async { gate.onInput(text(2, "llo"), session) },
                    async { gate.onInput(input(3, InputKind.KEY, x = null, y = null, keyName = "Enter"), session) },
                )
            advanceTimeBy(400)
            runCurrent()
            assertTrue(ports.performed.isEmpty())

            ports.typing = true
            advanceTimeBy(100)
            runCurrent()
            for (r in results) assertNull(r.await())
            assertEquals(
                listOf(
                    ControlCommand.Text("he"),
                    ControlCommand.Text("llo"),
                    ControlCommand.Key(NamedKey.ENTER, 0),
                ),
                ports.performed,
            )
        }

    private fun touch(seq: Long, phase: TouchPhase, x: Float = 0.25f, y: Float = 0.5f, serial: Long = 4) =
        PhoneScreenInbound.Input("s1", seq, serial, InputKind.TOUCH, x, y, null, null, null, null, null, null, 0, null, phase)

    @Test
    fun touch_isGatedPerMessage_withoutWaitingForTyping() =
        runTest {
            val gate = gate()
            ports.typing = false
            assertNull(gate.onInput(touch(1, TouchPhase.DOWN), session))
            assertNull(gate.onInput(touch(2, TouchPhase.MOVE, x = 0.5f), session))
            assertNull(gate.onInput(touch(3, TouchPhase.UP, x = 0.5f), session))
            assertEquals(
                listOf(
                    ControlCommand.Touch(TouchPhase.DOWN, 250f, 1000f),
                    ControlCommand.Touch(TouchPhase.MOVE, 500f, 1000f),
                    ControlCommand.Touch(TouchPhase.UP, 500f, 1000f),
                ),
                ports.performed,
            )
            // The switch is read from storage for every touch message, never remembered from the down.
            assertEquals(3, ports.switchReads)
            assertEquals(0L, testScheduler.currentTime)
            assertEquals(0, ports.touchReleases)
        }

    @Test
    fun touchRefusedBecauseControlWentAway_liftsTheHeldTouch() =
        runTest {
            val gate = gate()
            assertNull(gate.onInput(touch(1, TouchPhase.DOWN), session))

            ports.mayControl = false
            assertEquals(ControlRefusal.SWITCH_OFF, gate.onInput(touch(2, TouchPhase.MOVE), session))
            assertEquals(1, ports.touchReleases)
            ports.mayControl = true

            ports.locked = true
            assertEquals(ControlRefusal.LOCKED, gate.onInput(touch(3, TouchPhase.MOVE), session))
            assertEquals(2, ports.touchReleases)
            ports.locked = false

            assertEquals(ControlRefusal.STALE_SERIAL, gate.onInput(touch(4, TouchPhase.MOVE, serial = 3), session))
            assertEquals(3, ports.touchReleases)

            ports.reportedFor = { MirrorCapabilities.NONE }
            assertEquals(ControlRefusal.NOT_OFFERED, gate.onInput(touch(5, TouchPhase.MOVE), session))
            assertEquals(4, ports.touchReleases)
            ports.reportedFor = { MirrorCapabilities(control = true, typing = true) }

            val appSession = session.copy(scope = CapturedScope.APP)
            assertEquals(ControlRefusal.APP_SCOPE, gate.onInput(touch(6, TouchPhase.MOVE), appSession))
            assertEquals(5, ports.touchReleases)

            ports.connected = false
            assertEquals(ControlRefusal.SERVICE_OFF, gate.onInput(touch(7, TouchPhase.MOVE), session))
            assertEquals(6, ports.touchReleases)
            assertEquals(1, ports.performed.size)
        }

    @Test
    fun touchRefusedForItsOwnSake_leavesTheHeldTouchAlone() =
        runTest {
            val gate = gate()
            assertNull(gate.onInput(touch(5, TouchPhase.DOWN), session))
            assertEquals(ControlRefusal.REPLAYED_SEQ, gate.onInput(touch(5, TouchPhase.MOVE), session))
            assertEquals(ControlRefusal.WRONG_SESSION, gate.onInput(touch(6, TouchPhase.MOVE), null))
            ports.mayControl = false
            // Only touch refusals lift; a refused tap is not part of the held touch.
            assertEquals(ControlRefusal.SWITCH_OFF, gate.onInput(input(7), session))
            assertEquals(0, ports.touchReleases)
            assertEquals(1, ports.performed.size)
        }

    @Test
    fun touchBuildOff_isRefused() =
        runTest {
            assertEquals(ControlRefusal.BUILD_OFF, gate(buildEnabled = false).onInput(touch(1, TouchPhase.DOWN), session))
            assertTrue(ports.performed.isEmpty())
        }

    @Test
    fun textHeldPast1500ms_isDropped() =
        runTest {
            val gate = gate()
            ports.typing = false
            val held = async { gate.onInput(text(1, "late"), session) }
            advanceTimeBy(1_499)
            runCurrent()
            assertFalse(held.isCompleted)
            advanceTimeBy(60)
            runCurrent()
            assertEquals(ControlRefusal.UNMAPPABLE, held.await())
            assertTrue(ports.performed.isEmpty())

            // Gestures never wait for typing.
            assertNull(gate.onInput(input(2), session))
            assertEquals(1, ports.performed.size)
        }
}
