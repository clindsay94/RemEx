package com.clindsay94.remex.screenmirror

import android.accessibilityservice.AccessibilityService
import com.clindsay94.remex.service.RemexControlService
import kotlin.math.abs
import kotlin.math.min
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ControlMapperTest {
    private val w = 1000
    private val h = 2000

    private fun input(
        kind: InputKind,
        x: Float? = null,
        y: Float? = null,
        x2: Float? = null,
        y2: Float? = null,
        durationMs: Int? = null,
        dy: Float? = null,
        scale: Float? = null,
        keyName: String? = null,
        meta: Int = 0,
        text: String? = null,
    ) = PhoneScreenInbound.Input("s1", 1, 1, kind, x, y, x2, y2, durationMs, dy, scale, keyName, meta, text)

    private fun strokesOf(command: ControlCommand?): List<ControlStroke> = (command as ControlCommand.Gesture).strokes

    @Test
    fun tap_isOneStrokeAtDisplayPixel() {
        val strokes = strokesOf(mapControlInput(input(InputKind.TAP, x = 0.25f, y = 0.5f), w, h))

        assertEquals(listOf(ControlStroke(250f, 1000f, 250f, 1000f, startMs = 0, durationMs = 50)), strokes)

        val corner = strokesOf(mapControlInput(input(InputKind.TAP, x = 1f, y = 1f), w, h)).single()
        assertEquals(999f, corner.fromX)
        assertEquals(1999f, corner.fromY)
        val origin = strokesOf(mapControlInput(input(InputKind.TAP, x = 0f, y = 0f), w, h)).single()
        assertEquals(0f, origin.fromX)
        assertEquals(0f, origin.fromY)

        assertNull(mapControlInput(input(InputKind.TAP, x = 0.5f, y = 0.5f), 0, h))
        assertNull(mapControlInput(input(InputKind.TAP, x = 0.5f, y = 0.5f), w, -1))
        assertNull(mapControlInput(input(InputKind.TAP, x = 0.5f), w, h))
    }

    @Test
    fun touch_mapsToItsPhaseAtTheDisplayPixel_likeTap() {
        fun touch(phase: TouchPhase?, x: Float?, y: Float?) =
            PhoneScreenInbound.Input("s1", 1, 1, InputKind.TOUCH, x, y, null, null, null, null, null, null, 0, null, phase)

        for (phase in TouchPhase.entries) {
            assertEquals(ControlCommand.Touch(phase, 250f, 1000f), mapControlInput(touch(phase, 0.25f, 0.5f), w, h))
        }
        assertEquals(ControlCommand.Touch(TouchPhase.MOVE, 999f, 1999f), mapControlInput(touch(TouchPhase.MOVE, 1f, 1f), w, h))
        assertEquals(ControlCommand.Touch(TouchPhase.DOWN, 0f, 0f), mapControlInput(touch(TouchPhase.DOWN, 0f, 0f), w, h))
        assertNull(mapControlInput(touch(null, 0.5f, 0.5f), w, h))
        assertNull(mapControlInput(touch(TouchPhase.DOWN, null, 0.5f), w, h))
        assertNull(mapControlInput(touch(TouchPhase.DOWN, 0.5f, 0.5f), 0, h))
    }

    @Test
    fun scroll_movesTwelveHundredthsPerDetent_cappedAtEightTenths() {
        val oneUp = strokesOf(mapControlInput(input(InputKind.SCROLL, x = 0.5f, y = 0.25f, dy = 1f), w, h)).single()
        assertEquals(500f, oneUp.fromX)
        assertEquals(500f, oneUp.toX)
        assertEquals(500f, oneUp.fromY)
        // Wheel up scrolls content up the page, so the finger moves down.
        assertEquals(500f + 0.12f * h, oneUp.toY, 0.01f)

        val twoDown = strokesOf(mapControlInput(input(InputKind.SCROLL, x = 0.5f, y = 0.75f, dy = -2f), w, h)).single()
        assertEquals(1500f - 0.24f * h, twoDown.toY, 0.01f)

        val capped = strokesOf(mapControlInput(input(InputKind.SCROLL, x = 0.5f, y = 0.1f, dy = 10f), w, h)).single()
        assertEquals(200f + 0.8f * h, capped.toY, 0.01f)
        val cappedDown = strokesOf(mapControlInput(input(InputKind.SCROLL, x = 0.5f, y = 0.9f, dy = -7f), w, h)).single()
        assertEquals(1800f - 0.8f * h, cappedDown.toY, 0.01f)

        val atEdge = strokesOf(mapControlInput(input(InputKind.SCROLL, x = 0.5f, y = 0.95f, dy = 3f), w, h)).single()
        assertEquals(1999f, atEdge.toY)
        assertEquals(0L, atEdge.startMs)
        assertEquals(SCROLL_STROKE_MS, atEdge.durationMs)
    }

    @Test
    fun scrollShorterThanTouchSlop_isUnmappable() {
        // Android delivers a stroke under its touch slop as a tap on whatever is under the pointer.
        assertNull(mapControlInput(input(InputKind.SCROLL, x = 0.5f, y = 0.5f, dy = 1e-6f), w, h))
        assertNull(mapControlInput(input(InputKind.SCROLL, x = 0.5f, y = 0.5f, dy = 0.01f), w, h))
        // 0.24 detent = 0.0288 of the height, just under the 0.03 minimum; 0.26 = 0.0312, just over.
        assertNull(mapControlInput(input(InputKind.SCROLL, x = 0.5f, y = 0.5f, dy = 0.24f), w, h))
        assertNull(mapControlInput(input(InputKind.SCROLL, x = 0.5f, y = 0.5f, dy = -0.24f), w, h))
        val justOver = strokesOf(mapControlInput(input(InputKind.SCROLL, x = 0.5f, y = 0.5f, dy = 0.26f), w, h)).single()
        assertEquals(0.0312f * h, justOver.toY - justOver.fromY, 0.01f)
    }

    @Test
    fun scrollNearTopEdge_keepsItsFullLength_onScreen() {
        for ((y, dy) in listOf(0f to -1f, 0.02f to -3f, 0.1f to -10f)) {
            val s = strokesOf(mapControlInput(input(InputKind.SCROLL, x = 0.5f, y = y, dy = dy), w, h)).single()
            val expected = min(abs(dy) * 0.12f, 0.8f) * h
            assertEquals("y=$y dy=$dy", expected, s.fromY - s.toY, 0.01f)
            assertTrue("y=$y dy=$dy: $s", s.fromY in 0f..1999f && s.toY in 0f..1999f)
            assertEquals(0f, s.toY, 0.01f)
        }
    }

    @Test
    fun scrollNearBottomEdge_keepsItsFullLength_onScreen() {
        for ((y, dy) in listOf(1f to 1f, 0.95f to 3f, 0.9f to 10f)) {
            val s = strokesOf(mapControlInput(input(InputKind.SCROLL, x = 0.5f, y = y, dy = dy), w, h)).single()
            val expected = min(abs(dy) * 0.12f, 0.8f) * h
            assertEquals("y=$y dy=$dy", expected, s.toY - s.fromY, 0.01f)
            assertTrue("y=$y dy=$dy: $s", s.fromY in 0f..1999f && s.toY in 0f..1999f)
            assertEquals(1999f, s.toY, 0.01f)
        }
    }

    @Test
    fun pinch_isTwoSymmetricStrokes() {
        for (scale in listOf(2f, 0.5f, 4f, 0.25f, 1.25f)) {
            val strokes = strokesOf(mapControlInput(input(InputKind.PINCH, x = 0.5f, y = 0.5f, scale = scale), w, h))
            assertEquals(2, strokes.size)
            val (a, b) = strokes
            val cx = 500f
            val cy = 1000f
            assertEquals(cx - a.fromX, b.fromX - cx, 0.01f)
            assertEquals(cx - a.toX, b.toX - cx, 0.01f)
            assertEquals(a.fromY, b.fromY, 0f)
            assertEquals(cy, a.fromY, 0f)
            assertEquals(cy, a.toY, 0f)
            assertEquals(scale, (b.toX - a.toX) / (b.fromX - a.fromX), 0.001f)
            assertEquals(a.startMs, b.startMs)
            assertEquals(200L, a.durationMs)
            assertEquals(200L, b.durationMs)
            for (s in strokes) {
                for (px in listOf(s.fromX, s.toX)) assertTrue("$px", px in 0f..(w - 1).toFloat())
            }
        }

        // Near a side edge the span shrinks to stay on screen, still symmetric.
        val edge = strokesOf(mapControlInput(input(InputKind.PINCH, x = 0.05f, y = 0.5f, scale = 2f), w, h))
        assertEquals(50f - edge[0].toX, edge[1].toX - 50f, 0.01f)
        assertTrue(edge[0].toX >= 0f)
    }

    @Test
    fun pinchCentredOnSideEdge_stillPinchesOnScreen() {
        for (x in listOf(0f, 1f)) {
            for (scale in listOf(2f, 0.5f, 4f, 0.25f)) {
                val strokes = strokesOf(mapControlInput(input(InputKind.PINCH, x = x, y = 0.5f, scale = scale), w, h))
                assertEquals(2, strokes.size)
                val (a, b) = strokes
                for (s in strokes) {
                    for (px in listOf(s.fromX, s.toX)) assertTrue("x=$x scale=$scale px=$px", px in 0f..(w - 1).toFloat())
                }
                assertTrue(b.fromX > a.fromX)
                assertTrue(b.toX > a.toX)
                assertEquals(scale, (b.toX - a.toX) / (b.fromX - a.fromX), 0.001f)
                assertEquals((a.fromX + b.fromX) / 2, (a.toX + b.toX) / 2, 0.01f)
            }
        }
        // A one-pixel-wide display leaves no room for two fingers.
        assertNull(mapControlInput(input(InputKind.PINCH, x = 0f, y = 0.5f, scale = 2f), 1, h))
    }

    @Test
    fun durations_areClamped() {
        fun duration(kind: InputKind, ms: Int?, vararg extra: Pair<String, Float>): Long? {
            val fields = extra.toMap()
            val command =
                mapControlInput(
                    input(kind, x = 0.5f, y = 0.5f, x2 = fields["x2"], y2 = fields["y2"], durationMs = ms, scale = fields["scale"]),
                    w,
                    h,
                ) ?: return null
            return strokesOf(command).first().durationMs
        }

        assertEquals(600L, duration(InputKind.LONG_PRESS, null))
        assertEquals(300L, duration(InputKind.LONG_PRESS, 10))
        assertEquals(1234L, duration(InputKind.LONG_PRESS, 1234))
        assertEquals(3000L, duration(InputKind.LONG_PRESS, 60_000))

        val to = arrayOf("x2" to 0.5f, "y2" to 0.9f)
        assertEquals(30L, duration(InputKind.SWIPE, 1, *to))
        assertEquals(30L, duration(InputKind.SWIPE, -500, *to))
        assertEquals(450L, duration(InputKind.SWIPE, 450, *to))
        assertEquals(3000L, duration(InputKind.SWIPE, Int.MAX_VALUE, *to))
        assertNull(duration(InputKind.SWIPE, null, *to))

        assertEquals(200L, duration(InputKind.PINCH, null, "scale" to 2f))
        assertEquals(50L, duration(InputKind.PINCH, 0, "scale" to 2f))
        assertEquals(1000L, duration(InputKind.PINCH, 5000, "scale" to 2f))

        val swipe = strokesOf(mapControlInput(input(InputKind.SWIPE, 0.1f, 0.2f, 0.9f, 0.8f, durationMs = 400), w, h)).single()
        assertEquals(ControlStroke(100f, 400f, 900f, 1600f, startMs = 0, durationMs = 400), swipe)
        val press = strokesOf(mapControlInput(input(InputKind.LONG_PRESS, 0.3f, 0.3f), w, h)).single()
        assertEquals(press.fromX, press.toX)
        assertEquals(press.fromY, press.toY)
    }

    @Test
    fun global_mapsSixNames() {
        val expected =
            mapOf(
                "back" to GlobalAction.BACK,
                "home" to GlobalAction.HOME,
                "recents" to GlobalAction.RECENTS,
                "notifications" to GlobalAction.NOTIFICATIONS,
                "lock" to GlobalAction.LOCK,
                "allApps" to GlobalAction.ALL_APPS,
            )
        for ((name, action) in expected) {
            assertEquals(ControlCommand.Global(action), mapControlInput(input(InputKind.GLOBAL, keyName = name), w, h))
        }
        assertEquals(6, GlobalAction.entries.size)
        assertNull(mapControlInput(input(InputKind.GLOBAL, keyName = "power"), w, h))
        for (near in listOf("allapps", "AllApps", "all_apps", "apps")) {
            assertNull(near, mapControlInput(input(InputKind.GLOBAL, keyName = near), w, h))
        }

        assertEquals(
            ControlCommand.Key(NamedKey.ARROW_UP, 2),
            mapControlInput(input(InputKind.KEY, keyName = "ArrowUp", meta = 2), w, h),
        )
        assertEquals(9, NamedKey.entries.size)
        assertEquals(ControlCommand.Text("hi\n"), mapControlInput(input(InputKind.TEXT, text = "hi\n"), w, h))
    }

    @Test
    fun global_eachActionHasItsOwnAndroidAction() {
        assertEquals(
            AccessibilityService.GLOBAL_ACTION_ACCESSIBILITY_ALL_APPS,
            RemexControlService.globalActionId(GlobalAction.ALL_APPS),
        )
        assertEquals(AccessibilityService.GLOBAL_ACTION_LOCK_SCREEN, RemexControlService.globalActionId(GlobalAction.LOCK))
        val ids = GlobalAction.entries.map { RemexControlService.globalActionId(it) }
        assertEquals(ids.toString(), GlobalAction.entries.size, ids.toSet().size)
    }
}
