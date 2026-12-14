package com.clindsay94.remex.service

import android.content.Context
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.mockito.kotlin.mock

class PhoneScreenUplinkPreflightTest {
    private val context: Context = mock()
    private val target = ChannelTarget("192.168.1.20", 5005, "client 1&x")

    @Test
    fun blankToken_refusedBeforeConnect() =
        runBlocking {
            assertEquals(UplinkRefusal.BLANK_TOKEN, uplinkPreflight("192.168.1.20", "  ", "pin"))
            val connector = FakeUplinkConnector()

            assertFalse(PhoneScreenUplink(connector).connect(context, target, " "))
            assertTrue(connector.opened.isEmpty())
        }

    @Test
    fun missingPin_refusedBeforeConnect() =
        runBlocking {
            assertEquals(UplinkRefusal.MISSING_PIN, uplinkPreflight("192.168.1.20", "tok", null))
            assertEquals(UplinkRefusal.MISSING_PIN, uplinkPreflight("192.168.1.20", "tok", " "))
            val connector = FakeUplinkConnector(pin = null)

            assertFalse(PhoneScreenUplink(connector).connect(context, target, "tok"))
            assertTrue(connector.opened.isEmpty())
        }

    @Test
    fun missingSecret_refusedBeforeConnect() =
        runBlocking {
            val connector = FakeUplinkConnector(secret = null)

            assertFalse(PhoneScreenUplink(connector).connect(context, target, "tok"))
            assertTrue(connector.opened.isEmpty())
        }

    @Test
    fun url_hasOnlyClientIdAndToken() =
        runBlocking {
            assertNull(uplinkPreflight("192.168.1.20", "tok", "pin"))
            val connector = FakeUplinkConnector()

            assertTrue(PhoneScreenUplink(connector).connect(context, target, "a+b/c=&d"))

            assertEquals(
                listOf("wss://192.168.1.20:5005/ws/phone-screen?clientId=client+1%26x&token=a%2Bb%2Fc%3D%26d"),
                connector.opened,
            )
        }

    @Test
    fun connect_sendsTheReconnectProofBeforeReportingOpen() =
        runBlocking {
            val connector = FakeUplinkConnector()

            assertTrue(PhoneScreenUplink(connector).connect(context, target, "tok"))

            val proof = org.json.JSONObject(connector.socket.texts.single())
            assertEquals("reconnect_proof", proof.getString("type"))
            assertEquals("client 1&x", proof.getJSONObject("reconnectProof").getString("clientId"))
            assertTrue(proof.getJSONObject("reconnectProof").getString("proofHmac").isNotBlank())
        }
}
