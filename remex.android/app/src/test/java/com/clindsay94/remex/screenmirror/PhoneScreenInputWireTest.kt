package com.clindsay94.remex.screenmirror

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class PhoneScreenInputWireTest {
    private fun inputJson(vararg fields: Pair<String, Any>): String {
        val body = JSONObject().put("sessionId", "s1").put("seq", 7).put("streamSerial", 3)
        for ((key, value) in fields) body.put(key, value)
        return JSONObject()
            .put("type", "phone_screen_input")
            .put("protocolVersion", 2)
            .put("phoneScreenInput", body)
            .toString()
    }

    private fun assertIgnored(json: String) {
        assertTrue(json, parsePhoneScreen(json) is PhoneScreenInbound.Ignored)
    }

    private fun assertParsed(json: String) {
        assertTrue(json, parsePhoneScreen(json) is PhoneScreenInbound.Input)
    }

    @Test
    fun input_roundTripsAllFields() {
        val swipe =
            """
            {"type":"phone_screen_input","protocolVersion":2,"phoneScreenInput":{
              "sessionId":"sess-1","seq":4294967296,"streamSerial":12,"kind":"swipe",
              "x":0.25,"y":0.5,"x2":0.75,"y2":1,"durationMs":400}}
            """.trimIndent()
        assertEquals(
            PhoneScreenInbound.Input(
                sessionId = "sess-1",
                seq = 4_294_967_296L,
                streamSerial = 12L,
                kind = InputKind.SWIPE,
                x = 0.25f,
                y = 0.5f,
                x2 = 0.75f,
                y2 = 1f,
                durationMs = 400,
                dy = null,
                scale = null,
                keyName = null,
                meta = 0,
                text = null,
            ),
            parsePhoneScreen(swipe),
        )

        val longPress = parsePhoneScreen(inputJson("kind" to "longPress", "x" to 0, "y" to 0.1, "durationMs" to 900))
        assertEquals(
            PhoneScreenInbound.Input("s1", 7, 3, InputKind.LONG_PRESS, 0f, 0.1f, null, null, 900, null, null, null, 0, null),
            longPress,
        )
        val scroll = parsePhoneScreen(inputJson("kind" to "scroll", "x" to 0.5, "y" to 0.5, "dy" to -2.5))
        assertEquals(-2.5f, (scroll as PhoneScreenInbound.Input).dy)
        val pinch = parsePhoneScreen(inputJson("kind" to "pinch", "x" to 0.5, "y" to 0.5, "scale" to 1.25))
        assertEquals(1.25f, (pinch as PhoneScreenInbound.Input).scale)
        assertEquals(null, pinch.durationMs)
        val global = parsePhoneScreen(inputJson("kind" to "global", "keyName" to "notifications"))
        assertEquals("notifications", (global as PhoneScreenInbound.Input).keyName)
        val key = parsePhoneScreen(inputJson("kind" to "key", "keyName" to "ArrowLeft", "meta" to 5))
        assertEquals(InputKind.KEY, (key as PhoneScreenInbound.Input).kind)
        assertEquals("ArrowLeft", key.keyName)
        assertEquals(5, key.meta)
        val text = parsePhoneScreen(inputJson("kind" to "text", "text" to "héllo\r\nwörld\t😀"))
        assertEquals("héllo\nwörld\t😀", (text as PhoneScreenInbound.Input).text)
        assertParsed(inputJson("kind" to "tap", "x" to 1, "y" to 0))

        for (kind in InputKind.entries) assertEquals(kind, InputKind.fromWire(kind.wire))
    }

    @Test
    fun coordinateOutsideUnitRangeOrNaN_isIgnored() {
        assertParsed(inputJson("kind" to "tap", "x" to 1.0, "y" to 0.0))
        for (bad in listOf(1.5, -0.01, 1.0001)) {
            assertIgnored(inputJson("kind" to "tap", "x" to bad, "y" to 0.5))
            assertIgnored(inputJson("kind" to "tap", "x" to 0.5, "y" to bad))
            assertIgnored(
                inputJson("kind" to "swipe", "x" to 0.5, "y" to 0.5, "x2" to bad, "y2" to 0.5, "durationMs" to 300),
            )
            assertIgnored(
                inputJson("kind" to "swipe", "x" to 0.5, "y" to 0.5, "x2" to 0.5, "y2" to bad, "durationMs" to 300),
            )
        }
        val envelope = """{"type":"phone_screen_input","phoneScreenInput":{"sessionId":"s1","seq":1,"streamSerial":1,"""
        assertIgnored(envelope + """"kind":"tap","x":NaN,"y":0.5}}""")
        assertIgnored(envelope + """"kind":"tap","x":Infinity,"y":0.5}}""")
        assertIgnored(envelope + """"kind":"tap","x":1e999,"y":0.5}}""")
        assertIgnored(envelope + """"kind":"tap","x":"0.5","y":0.5}}""")
        assertIgnored(envelope + """"kind":"scroll","x":0.5,"y":0.5,"dy":NaN}}""")
    }

    @Test
    fun textOver4096_isIgnored() {
        assertParsed(inputJson("kind" to "text", "text" to "a".repeat(4096)))
        assertIgnored(inputJson("kind" to "text", "text" to "a".repeat(4097)))
        assertIgnored(inputJson("kind" to "text", "text" to ""))
        assertIgnored(inputJson("kind" to "text", "text" to "a\u0000b"))
        assertIgnored(inputJson("kind" to "text", "text" to "a\rb"))
        assertIgnored(inputJson("kind" to "text", "text" to "a\u001bb"))
        assertIgnored(inputJson("kind" to "text", "text" to "lone \uD83D high"))
        assertIgnored(inputJson("kind" to "text", "text" to "lone \uDE00 low"))
        assertIgnored(inputJson("kind" to "text", "text" to "ends high \uD83D"))
        assertIgnored(inputJson("kind" to "text", "text" to 42))
    }

    @Test
    fun textUnderCapOnceCrlfIsNormalised_isParsed() {
        // 4098 units on the wire, 2732 once CRLF becomes LF; the PC measures after normalising too.
        val raw = "a\r\n".repeat(1366)
        val parsed = parsePhoneScreen(inputJson("kind" to "text", "text" to raw))
        assertEquals("a\n".repeat(1366), (parsed as PhoneScreenInbound.Input).text)
        assertIgnored(inputJson("kind" to "text", "text" to "a".repeat(4096) + "\r\n"))
    }

    @Test
    fun scrollDyThatRoundsToZero_isIgnored() {
        assertIgnored(inputJson("kind" to "scroll", "x" to 0.5, "y" to 0.5, "dy" to 1e-300))
        assertIgnored(inputJson("kind" to "scroll", "x" to 0.5, "y" to 0.5, "dy" to -1e-50))
        assertParsed(inputJson("kind" to "scroll", "x" to 0.5, "y" to 0.5, "dy" to 0.01))
    }

    @Test
    fun explicitNullInRequiredField_isIgnored() {
        assertIgnored(inputJson("kind" to "tap", "x" to 0.5, "y" to JSONObject.NULL))
        assertIgnored(inputJson("kind" to "scroll", "x" to 0.5, "y" to 0.5, "dy" to JSONObject.NULL))
        assertIgnored(inputJson("kind" to "key", "keyName" to "Enter", "meta" to JSONObject.NULL))
        assertIgnored(inputJson("kind" to "text", "text" to JSONObject.NULL))
        val nullKind = JSONObject(inputJson("kind" to "tap", "x" to 0.5, "y" to 0.5))
        nullKind.getJSONObject("phoneScreenInput").put("kind", JSONObject.NULL)
        assertIgnored(nullKind.toString())
    }

    @Test
    fun durationAboveIntRange_isIgnored() {
        assertParsed(inputJson("kind" to "longPress", "x" to 0.5, "y" to 0.5, "durationMs" to Int.MAX_VALUE))
        val over = Int.MAX_VALUE.toLong() + 1
        assertIgnored(inputJson("kind" to "longPress", "x" to 0.5, "y" to 0.5, "durationMs" to over))
        assertIgnored(
            inputJson("kind" to "swipe", "x" to 0.5, "y" to 0.5, "x2" to 0.5, "y2" to 0.9, "durationMs" to Long.MAX_VALUE),
        )
        assertIgnored(inputJson("kind" to "pinch", "x" to 0.5, "y" to 0.5, "scale" to 2, "durationMs" to Int.MIN_VALUE - 1L))
    }

    @Test
    fun unknownKindOrKeyName_isIgnored() {
        assertIgnored(inputJson("kind" to "drag", "x" to 0.5, "y" to 0.5))
        assertIgnored(inputJson("kind" to "Tap", "x" to 0.5, "y" to 0.5))
        assertIgnored(inputJson("x" to 0.5, "y" to 0.5))
        assertIgnored(inputJson("kind" to "global", "keyName" to "power"))
        assertIgnored(inputJson("kind" to "global", "keyName" to "Back"))
        assertIgnored(inputJson("kind" to "global", "keyName" to "Enter"))
        assertIgnored(inputJson("kind" to "global", "keyName" to "allapps"))
        assertIgnored(inputJson("kind" to "global", "keyName" to "all_apps"))
        assertIgnored(inputJson("kind" to "key", "keyName" to "allApps", "meta" to 0))
        assertIgnored(inputJson("kind" to "key", "keyName" to "back", "meta" to 0))
        assertIgnored(inputJson("kind" to "key", "keyName" to "F5", "meta" to 0))
        assertIgnored(inputJson("kind" to "key", "keyName" to "enter", "meta" to 0))
        for (name in listOf("back", "home", "recents", "notifications", "lock", "allApps")) {
            assertParsed(inputJson("kind" to "global", "keyName" to name))
        }
        val keys = listOf("Enter", "Backspace", "Delete", "ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown", "Tab", "Escape")
        for (name in keys) assertParsed(inputJson("kind" to "key", "keyName" to name, "meta" to 0))
    }

    @Test
    fun fieldTheKindDoesNotUse_isIgnored() {
        assertIgnored(inputJson("kind" to "tap", "x" to 0.5, "y" to 0.5, "durationMs" to 50))
        assertIgnored(inputJson("kind" to "tap", "x" to 0.5, "y" to 0.5, "x2" to 0.5))
        assertIgnored(inputJson("kind" to "tap", "x" to 0.5, "y" to 0.5, "meta" to 0))
        assertIgnored(inputJson("kind" to "tap", "x" to 0.5, "y" to 0.5, "extra" to 1))
        assertIgnored(inputJson("kind" to "scroll", "x" to 0.5, "y" to 0.5, "dy" to 1, "scale" to 2))
        assertIgnored(inputJson("kind" to "global", "keyName" to "back", "meta" to 0))
        assertIgnored(inputJson("kind" to "key", "keyName" to "Enter", "meta" to 0, "text" to "a"))
        assertIgnored(inputJson("kind" to "text", "text" to "a", "x" to 0.5))
        // A null counts as omitted.
        assertParsed(inputJson("kind" to "tap", "x" to 0.5, "y" to 0.5, "x2" to JSONObject.NULL))

        // Missing required fields.
        assertIgnored(inputJson("kind" to "tap", "x" to 0.5))
        assertIgnored(inputJson("kind" to "swipe", "x" to 0.5, "y" to 0.5, "x2" to 0.5, "y2" to 0.5))
        assertIgnored(inputJson("kind" to "scroll", "x" to 0.5, "y" to 0.5))
        assertIgnored(inputJson("kind" to "key", "keyName" to "Enter"))

        // Bounds that are refused rather than clamped.
        assertIgnored(inputJson("kind" to "scroll", "x" to 0.5, "y" to 0.5, "dy" to 0))
        assertIgnored(inputJson("kind" to "scroll", "x" to 0.5, "y" to 0.5, "dy" to 10.5))
        assertParsed(inputJson("kind" to "scroll", "x" to 0.5, "y" to 0.5, "dy" to -10))
        assertIgnored(inputJson("kind" to "pinch", "x" to 0.5, "y" to 0.5, "scale" to 1.005))
        assertIgnored(inputJson("kind" to "pinch", "x" to 0.5, "y" to 0.5, "scale" to 0.2))
        assertIgnored(inputJson("kind" to "pinch", "x" to 0.5, "y" to 0.5, "scale" to 4.5))
        assertParsed(inputJson("kind" to "pinch", "x" to 0.5, "y" to 0.5, "scale" to 4))
        assertIgnored(inputJson("kind" to "key", "keyName" to "Enter", "meta" to 8))
        assertIgnored(inputJson("kind" to "key", "keyName" to "Enter", "meta" to -1))
        assertIgnored(inputJson("kind" to "longPress", "x" to 0.5, "y" to 0.5, "durationMs" to 600.5))

        // Envelope fields.
        val tap = arrayOf<Pair<String, Any>>("kind" to "tap", "x" to 0.5, "y" to 0.5)
        val noSession = JSONObject(inputJson(*tap)).apply { getJSONObject("phoneScreenInput").remove("sessionId") }
        assertIgnored(noSession.toString())
        val zeroSeq = JSONObject(inputJson(*tap)).apply { getJSONObject("phoneScreenInput").put("seq", 0) }
        assertIgnored(zeroSeq.toString())
        val fractionalSeq = JSONObject(inputJson(*tap)).apply { getJSONObject("phoneScreenInput").put("seq", 1.5) }
        assertIgnored(fractionalSeq.toString())
        val noSerial = JSONObject(inputJson(*tap)).apply { getJSONObject("phoneScreenInput").remove("streamSerial") }
        assertIgnored(noSerial.toString())
        assertIgnored("""{"type":"phone_screen_input","phoneScreenInput":"nope"}""")
        assertIgnored("""{"type":"phone_screen_input"}""")
    }

    @Test
    fun touch_parsesEveryPhase() {
        for (phase in TouchPhase.entries) {
            val parsed = parsePhoneScreen(inputJson("kind" to "touch", "phase" to phase.wire, "x" to 0.25, "y" to 1))
            assertEquals(
                PhoneScreenInbound.Input("s1", 7, 3, InputKind.TOUCH, 0.25f, 1f, null, null, null, null, null, null, 0, null, phase),
                parsed,
            )
            assertEquals(phase, TouchPhase.fromWire(phase.wire))
        }
        // cancel still carries the point; the phone ignores it.
        assertParsed(inputJson("kind" to "touch", "phase" to "cancel", "x" to 0, "y" to 0))
    }

    @Test
    fun touch_unknownOrMissingPhase_isIgnored() {
        for (bad in listOf<Any>("Down", "press", "", "DOWN", " up", 1, true, JSONObject())) {
            assertIgnored(inputJson("kind" to "touch", "phase" to bad, "x" to 0.5, "y" to 0.5))
        }
        assertIgnored(inputJson("kind" to "touch", "x" to 0.5, "y" to 0.5))
        assertIgnored(inputJson("kind" to "touch", "phase" to JSONObject.NULL, "x" to 0.5, "y" to 0.5))
        assertIgnored(inputJson("kind" to "touch", "phase" to "down", "x" to 0.5))
        assertIgnored(inputJson("kind" to "touch", "phase" to "down", "y" to 0.5))
        assertIgnored(inputJson("kind" to "touch", "phase" to "move", "x" to 1.01, "y" to 0.5))
        assertIgnored(inputJson("kind" to "touch", "phase" to "move", "x" to 0.5, "y" to -0.01))
    }

    @Test
    fun touch_refusesEveryOtherField_andPhaseIsRefusedOnOtherKinds() {
        val touch = arrayOf<Pair<String, Any>>("kind" to "touch", "phase" to "move", "x" to 0.5, "y" to 0.5)
        assertParsed(inputJson(*touch))
        for (extra in listOf<Pair<String, Any>>(
            "x2" to 0.5, "y2" to 0.5, "durationMs" to 50, "dy" to 1, "scale" to 2, "keyName" to "back", "meta" to 0,
            "text" to "a", "extra" to 1,
        )) {
            assertIgnored(inputJson(*touch, extra))
        }

        assertIgnored(inputJson("kind" to "tap", "x" to 0.5, "y" to 0.5, "phase" to "down"))
        assertIgnored(inputJson("kind" to "swipe", "x" to 0.5, "y" to 0.5, "x2" to 0.5, "y2" to 0.9, "durationMs" to 300, "phase" to "move"))
        assertIgnored(inputJson("kind" to "longPress", "x" to 0.5, "y" to 0.5, "phase" to "up"))
        assertIgnored(inputJson("kind" to "global", "keyName" to "back", "phase" to "down"))
        assertIgnored(inputJson("kind" to "text", "text" to "a", "phase" to "down"))
        val tap = parsePhoneScreen(inputJson("kind" to "tap", "x" to 0.5, "y" to 0.5))
        assertEquals(null, (tap as PhoneScreenInbound.Input).phase)
    }

    @Test
    fun response_reportsCapabilities() {
        val granted =
            JSONObject(
                PhoneScreenWire.responseJson(
                    "r1",
                    accepted = true,
                    reason = null,
                    capabilities = MirrorCapabilities(control = true, typing = true),
                ),
            ).getJSONObject("phoneScreenResponse").getJSONObject("capabilities")
        assertTrue(granted.getBoolean("control"))
        assertTrue(granted.getBoolean("typing"))
        assertFalse(granted.getBoolean("apps"))
        assertFalse(granted.getBoolean("copy"))

        val controlOnly =
            JSONObject(
                PhoneScreenWire.responseJson("r1", true, null, MirrorCapabilities(control = true, typing = false)),
            ).getJSONObject("phoneScreenResponse").getJSONObject("capabilities")
        assertTrue(controlOnly.getBoolean("control"))
        assertFalse(controlOnly.getBoolean("typing"))

        val defaulted =
            JSONObject(PhoneScreenWire.responseJson("r1", accepted = false, reason = "busy"))
                .getJSONObject("phoneScreenResponse")
                .getJSONObject("capabilities")
        assertFalse(defaulted.getBoolean("control"))
        assertFalse(defaulted.getBoolean("typing"))
        assertEquals(MirrorCapabilities(control = false, typing = false), MirrorCapabilities.NONE)
    }

    @Test
    fun meta_carriesCapabilities() {
        fun metaCaps(capabilities: MirrorCapabilities?): JSONObject {
            val json =
                if (capabilities == null) {
                    PhoneScreenWire.metaJson("s1", 1, 576, 1280, 0, 30, 4000, "enc", CapturedScope.SCREEN)
                } else {
                    PhoneScreenWire.metaJson("s1", 1, 576, 1280, 0, 30, 4000, "enc", CapturedScope.SCREEN, capabilities)
                }
            return JSONObject(json).getJSONObject("phoneScreenMeta").getJSONObject("capabilities")
        }

        val on = metaCaps(MirrorCapabilities(control = true, typing = true))
        assertTrue(on.getBoolean("control"))
        assertTrue(on.getBoolean("typing"))
        assertEquals(setOf("control", "typing"), on.keys().asSequence().toSet())

        val partial = metaCaps(MirrorCapabilities(control = true, typing = false))
        assertTrue(partial.getBoolean("control"))
        assertFalse(partial.getBoolean("typing"))

        val off = metaCaps(null)
        assertFalse(off.getBoolean("control"))
        assertFalse(off.getBoolean("typing"))
    }
}
