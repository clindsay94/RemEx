package com.clindsay94.remex.service

import android.content.Context
import com.clindsay94.remex.screenmirror.MirrorFrameQueue
import com.clindsay94.remex.screenmirror.PhoneScreenInbound
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.mockito.kotlin.mock

class PhoneScreenUplinkPumpTest {
    private val context: Context = mock()
    private val target = ChannelTarget("10.0.0.2", 5005, "client")
    private val connector = FakeUplinkConnector()
    private val uplink = PhoneScreenUplink(connector)
    private val queue = MirrorFrameQueue(capacity = 6, clock = { 0L })

    private fun connected() = runBlocking { assertTrue(uplink.connect(context, target, "tok")) }

    @Test
    fun pump_holdsFramesWhileSocketQueueIsOver256KiB() {
        connected()
        queue.offer(byteArrayOf(1), keyFrame = true)
        queue.offer(byteArrayOf(2), keyFrame = false)

        connector.socket.queued = 256L * 1024
        uplink.pump(queue)
        assertTrue(connector.socket.binaries.isEmpty())

        connector.socket.queued = 256L * 1024 - 1
        uplink.pump(queue)
        assertEquals(listOf(1, 2), connector.socket.binaries.map { it[0].toInt() })
    }

    @Test
    fun pump_sendsNothingBeforeTheProof() {
        val silent = FakeUplinkConnector(answerChallenge = false)
        val notYet = PhoneScreenUplink(silent)
        queue.offer(byteArrayOf(1), keyFrame = true)

        notYet.pump(queue)
        assertFalse(notYet.sendMeta("{}"))
        assertTrue(silent.socket.binaries.isEmpty())
    }

    @Test
    fun inboundText_isParsedAndClosedFiresOnce() {
        connected()
        val seen = mutableListOf<PhoneScreenInbound>()
        var closes = 0
        uplink.onText = { seen += it }
        uplink.onClosed = { closes++ }

        connector.listener!!.onText(
            connector.socket,
            """{"type":"phone_screen_keyframe","protocolVersion":2,"phoneScreenKeyframe":{"sessionId":"s1"}}""",
        )
        connector.listener!!.onClosed()
        connector.listener!!.onClosed()

        assertEquals(listOf<PhoneScreenInbound>(PhoneScreenInbound.Keyframe("s1")), seen)
        assertEquals(1, closes)
    }

    @Test
    fun localClose_doesNotReportARemoteClose() {
        connected()
        var closes = 0
        uplink.onClosed = { closes++ }

        uplink.close()
        connector.listener!!.onClosed()

        assertEquals(1000, connector.socket.closedWith)
        assertEquals(0, closes)
        assertFalse(uplink.sendMeta("{}"))
    }
}
