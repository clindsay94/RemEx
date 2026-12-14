package com.clindsay94.remex.screenmirror

import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min

/** `global` key names; the service turns each into its `AccessibilityService.GLOBAL_ACTION_*`. */
enum class GlobalAction(val wire: String) {
    BACK("back"),
    HOME("home"),
    RECENTS("recents"),
    NOTIFICATIONS("notifications"),
    LOCK("lock"),
    ALL_APPS("allApps"),
    ;

    companion object {
        fun fromWire(wire: String?): GlobalAction? = entries.firstOrNull { it.wire == wire }
    }
}

/** `key` key names, as the PC writes them. */
enum class NamedKey(val wire: String) {
    ENTER("Enter"),
    BACKSPACE("Backspace"),
    DELETE("Delete"),
    ARROW_LEFT("ArrowLeft"),
    ARROW_RIGHT("ArrowRight"),
    ARROW_UP("ArrowUp"),
    ARROW_DOWN("ArrowDown"),
    TAB("Tab"),
    ESCAPE("Escape"),
    ;

    companion object {
        fun fromWire(wire: String?): NamedKey? = entries.firstOrNull { it.wire == wire }
    }
}

/** `touch` phases: a held finger that follows the PC's pointer until `up` or `cancel`. */
enum class TouchPhase(val wire: String) {
    DOWN("down"),
    MOVE("move"),
    UP("up"),
    CANCEL("cancel"),
    ;

    companion object {
        fun fromWire(wire: String?): TouchPhase? = entries.firstOrNull { it.wire == wire }
    }
}

/** One straight finger movement in display pixels; a stroke whose ends match is a press. */
data class ControlStroke(
    val fromX: Float,
    val fromY: Float,
    val toX: Float,
    val toY: Float,
    val startMs: Long,
    val durationMs: Long,
)

sealed interface ControlCommand {
    data class Gesture(val strokes: List<ControlStroke>) : ControlCommand

    data class Global(val action: GlobalAction) : ControlCommand

    data class Key(val key: NamedKey, val meta: Int) : ControlCommand

    data class Text(val text: String) : ControlCommand

    /** One step of a held touch at display pixel ([x], [y]); handed to [LiveTouch], which never waits for it. */
    data class Touch(val phase: TouchPhase, val x: Float, val y: Float) : ControlCommand
}

internal const val TAP_STROKE_MS = 50L
internal const val SCROLL_STROKE_MS = 250L
private const val LONG_PRESS_DEFAULT_MS = 600
private const val PINCH_DEFAULT_MS = 200
private const val SCROLL_STEP = 0.12f
private const val SCROLL_MAX = 0.8f

// Above Android's touch slop (about 21-28 px) on any phone screen height.
private const val SCROLL_MIN = 0.03f
private const val PINCH_SPAN = 0.6f
private const val PINCH_MIN_SPAN = 0.1f

/**
 * Turns a parsed input into what the accessibility service performs on a [displayW] x [displayH] screen.
 * Null when the display size is unusable or a field the kind needs is missing.
 */
fun mapControlInput(input: PhoneScreenInbound.Input, displayW: Int, displayH: Int): ControlCommand? {
    if (displayW <= 0 || displayH <= 0) return null
    val maxX = (displayW - 1).toFloat()
    val maxY = (displayH - 1).toFloat()
    fun px(unit: Float?) = unit?.let { (it * displayW).coerceIn(0f, maxX) }
    fun py(unit: Float?) = unit?.let { (it * displayH).coerceIn(0f, maxY) }

    return when (input.kind) {
        InputKind.TAP -> {
            val x = px(input.x) ?: return null
            val y = py(input.y) ?: return null
            ControlCommand.Gesture(listOf(ControlStroke(x, y, x, y, 0, TAP_STROKE_MS)))
        }
        InputKind.LONG_PRESS -> {
            val x = px(input.x) ?: return null
            val y = py(input.y) ?: return null
            val ms = (input.durationMs ?: LONG_PRESS_DEFAULT_MS).coerceIn(300, 3000)
            ControlCommand.Gesture(listOf(ControlStroke(x, y, x, y, 0, ms.toLong())))
        }
        InputKind.SWIPE -> {
            val ms = input.durationMs?.coerceIn(30, 3000) ?: return null
            ControlCommand.Gesture(
                listOf(
                    ControlStroke(
                        px(input.x) ?: return null,
                        py(input.y) ?: return null,
                        px(input.x2) ?: return null,
                        py(input.y2) ?: return null,
                        0,
                        ms.toLong(),
                    ),
                ),
            )
        }
        InputKind.SCROLL -> {
            val x = px(input.x) ?: return null
            val y = py(input.y) ?: return null
            val dy = input.dy ?: return null
            val distance = min(min(abs(dy) * SCROLL_STEP, SCROLL_MAX) * displayH, maxY)
            // Android delivers a stroke shorter than its touch slop as a tap on whatever is under the pointer.
            if (distance < SCROLL_MIN * displayH) return null
            // Wheel up (positive) reveals content above, which a finger does by dragging down. Near an edge the
            // start moves inward instead of the stroke being cut short, so it still travels the whole distance.
            val (fromY, toY) =
                if (dy > 0) min(y, maxY - distance).let { it to it + distance }
                else max(y, distance).let { it to it - distance }
            ControlCommand.Gesture(listOf(ControlStroke(x, fromY, x, toY, 0, SCROLL_STROKE_MS)))
        }
        InputKind.PINCH -> {
            val cx = px(input.x) ?: return null
            val cy = py(input.y) ?: return null
            val scale = input.scale ?: return null
            val ms = (input.durationMs ?: PINCH_DEFAULT_MS).coerceIn(50, 1000).toLong()
            val shortSide = min(displayW, displayH)
            // The wider span shrinks near a side edge so both fingers stay on screen and symmetric; at the edge
            // itself it stops at a floor and the centre moves inward, or a pinch there would do nothing.
            val floor = min(PINCH_MIN_SPAN * shortSide, maxX)
            val wide = max(min(PINCH_SPAN * shortSide, 2 * min(cx, maxX - cx)), floor)
            if (wide <= 0f) return null
            val centre = cx.coerceIn(wide / 2, maxX - wide / 2)
            val (startSpan, endSpan) = if (scale >= 1f) wide / scale to wide else wide to wide * scale
            ControlCommand.Gesture(
                listOf(
                    ControlStroke(centre - startSpan / 2, cy, centre - endSpan / 2, cy, 0, ms),
                    ControlStroke(centre + startSpan / 2, cy, centre + endSpan / 2, cy, 0, ms),
                ),
            )
        }
        InputKind.GLOBAL -> GlobalAction.fromWire(input.keyName)?.let { ControlCommand.Global(it) }
        InputKind.KEY -> NamedKey.fromWire(input.keyName)?.let { ControlCommand.Key(it, input.meta) }
        InputKind.TEXT -> input.text?.let { ControlCommand.Text(it) }
        InputKind.TOUCH -> {
            val phase = input.phase ?: return null
            ControlCommand.Touch(phase, px(input.x) ?: return null, py(input.y) ?: return null)
        }
    }
}
