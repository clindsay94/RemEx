package com.clindsay94.remex.data

import com.clindsay94.remex.ui.screens.keepsPeekPoster
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * The phone half of the live peek (RemEx-xxz5f; docs/API_CONTRACTS.md §12): when the phone asks the PC
 * for a picture, and what each answer leaves on screen.
 */
class DesktopPeekPollerTest {

    private var now = 0L
    private var sends = 0
    private var sendSucceeds = true

    private val poller =
        DesktopPeekPoller<String>(
            send = {
                sends++
                sendSucceeds
            },
            nowMs = { now },
        )

    private fun start() = poller.setConditions(eligible = true, wanted = true)

    /** Runs the poller the way the app's loop does: tick, then sleep for as long as it says. */
    private fun runFor(ms: Long) {
        val end = now + ms
        while (true) {
            poller.tick()
            val wait = poller.msUntilNextTick() ?: run {
                now = end
                return
            }
            if (now + wait > end) {
                now = end
                return
            }
            now += maxOf(wait, 1L)
        }
    }

    @Test
    fun `a PC without the capability, or no authenticated connection, is never asked`() {
        poller.setConditions(eligible = false, wanted = true)
        runFor(60_000)
        assertEquals(0, sends)
        assertEquals(DesktopPeekState.Hidden, poller.state.value)
        assertNull(poller.msUntilNextTick())
    }

    @Test
    fun `without a lease, or in the background, the PC is never asked`() {
        // The app folds both into wanted: a peek lease held AND the app in the foreground.
        poller.setConditions(eligible = true, wanted = false)
        runFor(60_000)
        assertEquals(0, sends)
        assertEquals("nothing on screen has asked yet", DesktopPeekState.Hidden, poller.state.value)
        assertNull(poller.msUntilNextTick())
    }

    @Test
    fun `losing the lease pauses the asking but keeps the picture`() {
        start()
        poller.tick()
        poller.onReply(DesktopPeekReply.Ok, "picture")
        poller.setConditions(eligible = true, wanted = false)
        runFor(60_000)
        assertEquals(1, sends)
        assertEquals("a half-swiped page must not blink", DesktopPeekState.Image("picture"), poller.state.value)
    }

    @Test
    fun `losing eligibility stops the asking and hides the peek`() {
        start()
        poller.tick()
        poller.setConditions(eligible = false, wanted = true)
        runFor(60_000)
        assertEquals(1, sends)
        assertEquals(DesktopPeekState.Hidden, poller.state.value)
    }

    @Test
    fun `a reply while hidden is ignored`() {
        poller.onReply(DesktopPeekReply.Ok, "late")
        assertEquals(DesktopPeekState.Hidden, poller.state.value)
        assertNull(poller.lastImage.value)
    }

    @Test
    fun `resuming soon after a pause does not ask again inside the PC's one-second gate`() {
        start()
        poller.tick()
        now = 200
        poller.setConditions(eligible = true, wanted = false)
        now = 400
        start()
        poller.tick()
        assertEquals("the first request is still in flight", 1, sends)
    }

    @Test
    fun `activating asks at once and shows loading`() {
        start()
        assertEquals(DesktopPeekState.Loading, poller.state.value)
        poller.tick()
        assertEquals(1, sends)
    }

    @Test
    fun `the next request goes two seconds after a reply`() {
        start()
        poller.tick()
        now = 300
        poller.onReply(DesktopPeekReply.Ok, "a")
        assertEquals(DesktopPeekPoller.CADENCE_MS, poller.msUntilNextTick())
        now = 300 + DesktopPeekPoller.CADENCE_MS - 1
        poller.tick()
        assertEquals("not a millisecond early", 1, sends)
        now = 300 + DesktopPeekPoller.CADENCE_MS
        poller.tick()
        assertEquals(2, sends)
    }

    @Test
    fun `only one request is in flight at a time`() {
        start()
        poller.tick()
        now = 1_000
        poller.tick()
        now = 3_999
        poller.tick()
        assertEquals(1, sends)
    }

    @Test
    fun `an unanswered request times out after four seconds and is asked again`() {
        // The PC answers a rate-limited or invalid request with nothing at all.
        start()
        poller.tick()
        assertEquals(DesktopPeekPoller.TIMEOUT_MS, poller.msUntilNextTick())
        now = DesktopPeekPoller.TIMEOUT_MS
        poller.tick()
        assertEquals(2, sends)
        assertEquals(DesktopPeekState.Loading, poller.state.value)
    }

    @Test
    fun `a PC that answers every time is asked every two seconds`() {
        start()
        repeat(5) {
            poller.tick()
            poller.onReply(DesktopPeekReply.Ok, "frame$it")
            now += DesktopPeekPoller.CADENCE_MS
        }
        assertEquals(5, sends)
        assertEquals(DesktopPeekState.Image("frame4"), poller.state.value)
    }

    @Test
    fun `a send that could not be queued is retried after the timeout`() {
        sendSucceeds = false
        start()
        poller.tick()
        assertEquals(DesktopPeekPoller.TIMEOUT_MS, poller.msUntilNextTick())
        now = DesktopPeekPoller.TIMEOUT_MS - 1
        poller.tick()
        assertEquals(1, sends)
        now = DesktopPeekPoller.TIMEOUT_MS
        poller.tick()
        assertEquals(2, sends)
    }

    @Test
    fun `busy and held keep the last picture`() {
        start()
        poller.tick()
        poller.onReply(DesktopPeekReply.Ok, "picture")
        poller.onReply(DesktopPeekReply.Busy, null)
        assertEquals(DesktopPeekState.Image("picture"), poller.state.value)
        poller.onReply(DesktopPeekReply.Held, null)
        assertEquals(DesktopPeekState.Image("picture"), poller.state.value)
    }

    @Test
    fun `busy with no picture yet says unavailable rather than loading forever`() {
        start()
        poller.onReply(DesktopPeekReply.Busy, null)
        assertEquals(DesktopPeekState.Unavailable, poller.state.value)
    }

    @Test
    fun `locked and unavailable replace the picture, and the picture comes back after`() {
        start()
        poller.onReply(DesktopPeekReply.Ok, "picture")
        poller.onReply(DesktopPeekReply.Locked, null)
        assertEquals(DesktopPeekState.Locked, poller.state.value)
        poller.onReply(DesktopPeekReply.Unavailable, null)
        assertEquals(DesktopPeekState.Unavailable, poller.state.value)
        poller.onReply(DesktopPeekReply.Ok, "again")
        assertEquals(DesktopPeekState.Image("again"), poller.state.value)
    }

    @Test
    fun `an ok whose picture did not decode is unavailable`() {
        start()
        poller.onReply(DesktopPeekReply.Ok, null)
        assertEquals(DesktopPeekState.Unavailable, poller.state.value)
    }

    @Test
    fun `coming back shows the last picture at once, and a reset forgets it`() {
        start()
        poller.onReply(DesktopPeekReply.Ok, "picture")
        // A brief loss of eligibility on the same connection (host_info re-sent) keeps the picture.
        poller.setConditions(eligible = false, wanted = true)
        assertEquals("kept for the stream's poster", "picture", poller.lastImage.value)
        start()
        assertEquals(DesktopPeekState.Image("picture"), poller.state.value)

        poller.reset()
        assertEquals(DesktopPeekState.Hidden, poller.state.value)
        assertNull(poller.lastImage.value)
        start()
        assertEquals(DesktopPeekState.Loading, poller.state.value)
    }

    @Test
    fun `the capability is read from host_info, and its absence means an older PC`() {
        assertTrue(DesktopPeekPoller.parseSupported("""{"machineName":"PC","supportsDesktopPeek":true}"""))
        assertFalse(DesktopPeekPoller.parseSupported("""{"machineName":"PC","supportsDesktopPeek":false}"""))
        assertFalse(DesktopPeekPoller.parseSupported("""{"machineName":"PC"}"""))
        assertFalse(DesktopPeekPoller.parseSupported("not json"))
        assertFalse(DesktopPeekPoller.parseSupported(null))
    }

    @Test
    fun `the payload parser reads every state and only takes the bytes from ok`() {
        assertEquals(
            DesktopPeekPayload(DesktopPeekReply.Ok, "AAAA"),
            DesktopPeekPoller.parsePayload("""{"state":"ok","jpegBase64":"AAAA","width":480,"height":270}"""),
        )
        for (reply in DesktopPeekReply.entries.filter { it != DesktopPeekReply.Ok }) {
            assertEquals(
                DesktopPeekPayload(reply, null),
                DesktopPeekPoller.parsePayload("""{"state":"${reply.wire}","jpegBase64":"AAAA"}"""),
            )
        }
        assertEquals(DesktopPeekPayload(DesktopPeekReply.Ok, null), DesktopPeekPoller.parsePayload("""{"state":"ok"}"""))
        assertNull(DesktopPeekPoller.parsePayload("""{"state":"sideways"}"""))
        assertNull(DesktopPeekPoller.parsePayload("{"))
        assertNull(DesktopPeekPoller.parsePayload(null))
    }

    @Test
    fun `the stream poster stays until the stream shows, an error lands, or no stream was asked for`() {
        assertTrue(keepsPeekPoster(showsStream = false, hasError = false, openStartConsumed = false, streamRequested = false))
        assertTrue(keepsPeekPoster(showsStream = false, hasError = false, openStartConsumed = true, streamRequested = true))
        assertFalse(keepsPeekPoster(showsStream = true, hasError = false, openStartConsumed = true, streamRequested = true))
        assertFalse(keepsPeekPoster(showsStream = false, hasError = true, openStartConsumed = true, streamRequested = true))
        // A PC that cannot stream: the poster must not sit over the idle panel and its Start.
        assertFalse(keepsPeekPoster(showsStream = false, hasError = false, openStartConsumed = true, streamRequested = false))
    }
}
