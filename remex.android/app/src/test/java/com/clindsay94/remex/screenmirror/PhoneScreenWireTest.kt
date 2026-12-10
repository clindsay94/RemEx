package com.clindsay94.remex.screenmirror

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class PhoneScreenWireTest {
    @Test
    fun malformedJson_isIgnored() {
        val inputs =
            listOf(
                null,
                "",
                "not json",
                "[]",
                "{}",
                """{"type":5}""",
                """{"type":"phone_screen_request","protocolVersion":2}""",
                """{"type":"phone_screen_request","phoneScreenRequest":"nope"}""",
                """{"type":"phone_screen_request","phoneScreenRequest":{"streamToken":"t"}}""",
                """{"type":"phone_screen_request","phoneScreenRequest":{"requestId":"r"}}""",
                """{"type":"phone_screen_request","phoneScreenRequest":{"requestId":"  ","streamToken":"t"}}""",
                """{"type":"phone_screen_request","phoneScreenRequest":{"requestId":7,"streamToken":"t"}}""",
                """{"type":"phone_screen_stop","phoneScreenStop":{}}""",
                """{"type":"phone_screen_keyframe"}""",
                """{"type":"phone_screen_tune","phoneScreenTune":{"fps":5}}""",
                """{"type":"phone_screen_offer","phoneScreenOffer":{"offerId":"o"}}""",
                """{"type":"file_roots_request"}""",
            )

        for (input in inputs) {
            assertTrue("$input", parsePhoneScreen(input) is PhoneScreenInbound.Ignored)
        }
    }

    @Test
    fun request_roundTripsAllFields() {
        val json =
            """
            {"type":"phone_screen_request","protocolVersion":2,"phoneScreenRequest":{
              "requestId":"req-1","inReplyTo":"offer-9","streamToken":"tok_abc-123","pcName":"Desk PC",
              "wantsControl":true,"maxFps":30,"maxLongEdge":1280,"bitrateKbps":4000}}
            """.trimIndent()

        val parsed = parsePhoneScreen(json)

        assertEquals(
            PhoneScreenInbound.Request(
                requestId = "req-1",
                inReplyTo = "offer-9",
                streamToken = "tok_abc-123",
                pcName = "Desk PC",
                wantsControl = true,
                maxFps = 30,
                maxLongEdge = 1280,
                bitrateKbps = 4000,
            ),
            parsed,
        )
    }

    @Test
    fun request_optionalFieldsDefault() {
        val json =
            """{"type":"phone_screen_request","phoneScreenRequest":{"requestId":"r","streamToken":"t","inReplyTo":null}}"""

        assertEquals(
            PhoneScreenInbound.Request("r", null, "t", "", false, 0, 0, 0),
            parsePhoneScreen(json),
        )
    }

    @Test
    fun pcName_isTrimmedTo40CharsAndControlCharsRemoved() {
        val raw = "  Desk\u0000PC\n\u0007‮" + "x".repeat(60) + "  "
        val json =
            JSONObject()
                .put("type", "phone_screen_request")
                .put(
                    "phoneScreenRequest",
                    JSONObject().put("requestId", "r").put("streamToken", "t").put("pcName", raw),
                ).toString()

        val request = parsePhoneScreen(json) as PhoneScreenInbound.Request

        assertEquals(40, request.pcName.length)
        assertEquals("DeskPC" + "x".repeat(34), request.pcName)
        assertTrue(request.pcName.none { Character.isISOControl(it) })
    }

    @Test
    fun pcName_neverSplitsASurrogatePair() {
        assertEquals("a".repeat(39), sanitizePcName("a".repeat(39) + "😀"))
    }

    @Test
    fun stopKeyframeAndTune_parse() {
        assertEquals(
            PhoneScreenInbound.Stop("s1"),
            parsePhoneScreen("""{"type":"phone_screen_stop","phoneScreenStop":{"sessionId":"s1"}}"""),
        )
        assertEquals(
            PhoneScreenInbound.Keyframe("s1"),
            parsePhoneScreen("""{"type":"phone_screen_keyframe","phoneScreenKeyframe":{"sessionId":"s1"}}"""),
        )
        assertEquals(
            PhoneScreenInbound.Tune("s1", 5, 1500),
            parsePhoneScreen(
                """{"type":"phone_screen_tune","phoneScreenTune":{"sessionId":"s1","fps":5,"bitrateKbps":1500}}""",
            ),
        )
    }

    @Test
    fun builders_useTheEnvelopeAndSlotNames() {
        val offer = JSONObject(PhoneScreenWire.offerJson("o1"))
        assertEquals("phone_screen_offer", offer.getString("type"))
        assertEquals(2, offer.getInt("protocolVersion"))
        assertEquals("o1", offer.getJSONObject("phoneScreenOffer").getString("offerId"))

        val response = JSONObject(PhoneScreenWire.responseJson("r1", accepted = false, reason = "busy"))
        assertEquals("phone_screen_response", response.getString("type"))
        assertEquals(2, response.getInt("protocolVersion"))
        val body = response.getJSONObject("phoneScreenResponse")
        assertEquals("r1", body.getString("requestId"))
        assertFalse(body.getBoolean("accepted"))
        assertEquals("busy", body.getString("reason"))
        val caps = body.getJSONObject("capabilities")
        for (key in listOf("control", "typing", "apps", "copy")) {
            assertFalse(key, caps.getBoolean(key))
        }

        val accepted = JSONObject(PhoneScreenWire.responseJson("r1", accepted = true, reason = null))
        assertTrue(accepted.getJSONObject("phoneScreenResponse").isNull("reason"))

        val started = JSONObject(PhoneScreenWire.stateJson("s1", started = true, reason = null))
        assertEquals("phone_screen_state", started.getString("type"))
        assertEquals("started", started.getJSONObject("phoneScreenState").getString("state"))
        val stopped = JSONObject(PhoneScreenWire.stateJson("s1", started = false, reason = "locked"))
        assertEquals("stopped", stopped.getJSONObject("phoneScreenState").getString("state"))
        assertEquals("locked", stopped.getJSONObject("phoneScreenState").getString("reason"))
        assertEquals("s1", stopped.getJSONObject("phoneScreenState").getString("sessionId"))
    }

    @Test
    fun meta_carriesEveryField() {
        val meta =
            JSONObject(
                PhoneScreenWire.metaJson(
                    sessionId = "s1",
                    streamSerial = 3,
                    width = 576,
                    height = 1280,
                    rotation = 90,
                    fps = 30,
                    bitrateKbps = 4000,
                    encoderName = "c2.qti.avc.encoder",
                    capturedScope = CapturedScope.APP,
                ),
            )

        assertEquals("phone_screen_meta", meta.getString("type"))
        assertEquals(2, meta.getInt("protocolVersion"))
        val body = meta.getJSONObject("phoneScreenMeta")
        assertEquals("s1", body.getString("sessionId"))
        assertEquals(3L, body.getLong("streamSerial"))
        assertEquals(576, body.getInt("width"))
        assertEquals(1280, body.getInt("height"))
        assertEquals(90, body.getInt("rotation"))
        assertEquals(30, body.getInt("fps"))
        assertEquals(4000, body.getInt("bitrateKbps"))
        assertEquals("c2.qti.avc.encoder", body.getString("encoderName"))
        assertEquals("app", body.getString("capturedScope"))
        assertEquals(CapturedScope.SCREEN, CapturedScope.of(appPickerOffered = false))
        assertEquals(CapturedScope.APP, CapturedScope.of(appPickerOffered = true))
    }
}
