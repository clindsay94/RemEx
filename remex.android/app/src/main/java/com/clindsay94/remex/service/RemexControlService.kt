package com.clindsay94.remex.service

import android.accessibilityservice.AccessibilityService
import android.accessibilityservice.GestureDescription
import android.content.Intent
import android.graphics.Path
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.view.KeyEvent
import android.view.accessibility.AccessibilityEvent
import android.view.inputmethod.EditorInfo
import com.clindsay94.remex.screenmirror.ContinuedStrokes
import com.clindsay94.remex.screenmirror.ControlCommand
import com.clindsay94.remex.screenmirror.ControlStroke
import com.clindsay94.remex.screenmirror.GlobalAction
import com.clindsay94.remex.screenmirror.LiveTouch
import com.clindsay94.remex.screenmirror.MirrorScheduler
import com.clindsay94.remex.screenmirror.NamedKey
import com.clindsay94.remex.screenmirror.TouchSegment
import kotlin.coroutines.resume
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withTimeoutOrNull

/**
 * Carries out what the PC asks for while the phone is shared: gestures at screen coordinates, a held touch that
 * follows the PC's pointer ([LiveTouch], replayed as one continued stroke), the global
 * actions, and keys and text into the focused field through the accessibility input method. It reads nothing
 * from the screen or the field; every input has already passed the ControlGate.
 */
class RemexControlService : AccessibilityService() {
    private val main by lazy { Handler(Looper.getMainLooper()) }
    private val liveTouch: LiveTouch by lazy {
        LiveTouch(
            injector =
                ContinuedStrokes(
                    start = { segment, willContinue ->
                        GestureDescription.StrokeDescription(pathOf(segment), 0, segment.durationMs, willContinue)
                    },
                    extend = { previous, segment, willContinue ->
                        previous.continueStroke(pathOf(segment), 0, segment.durationMs, willContinue)
                    },
                    dispatch = ::dispatchStroke,
                    report = { token, completed -> liveTouch.onSegmentDone(token, completed) },
                ),
            scheduler =
                MirrorScheduler { ms, block ->
                    val run = Runnable(block)
                    main.postDelayed(run, ms)
                    MirrorScheduler.Cancel { main.removeCallbacks(run) }
                },
            clock = SystemClock::uptimeMillis,
        )
    }

    override fun onServiceConnected() {
        instance = this
        _connected.value = true
    }

    override fun onUnbind(intent: Intent?): Boolean {
        liveTouch.abandon()
        disconnect()
        return super.onUnbind(intent)
    }

    override fun onDestroy() {
        liveTouch.abandon()
        disconnect()
        super.onDestroy()
    }

    // The config requests no event types, so nothing arrives here.
    override fun onAccessibilityEvent(event: AccessibilityEvent?) = Unit

    override fun onInterrupt() = liveTouch.release()

    // A stale instance torn down after a new one bound must not report the live one as gone.
    private fun disconnect() {
        if (instance === this) {
            instance = null
            _connected.value = false
        }
    }

    private suspend fun gesture(strokes: List<ControlStroke>): Boolean {
        if (strokes.isEmpty() || strokes.size > GestureDescription.getMaxStrokeCount()) return false
        val end = strokes.maxOf { it.startMs + it.durationMs }
        if (end > GestureDescription.getMaxGestureDuration()) return false
        // A wheel or pinch right after a click would otherwise cancel the click's lift instead of letting it land.
        if (liveTouch.lifting) withTimeoutOrNull(LIFT_WAIT_MS) { while (liveTouch.held) delay(LIFT_POLL_MS) }
        // The builder and dispatchGesture throw on what they refuse (bounds, a torn-down connection); that is a
        // gesture not performed, never a crash of the input consumer.
        val description =
            runCatching {
                val builder = GestureDescription.Builder()
                for (s in strokes) {
                    val path = Path().apply { moveTo(s.fromX, s.fromY) }
                    if (s.toX != s.fromX || s.toY != s.fromY) path.lineTo(s.toX, s.toY)
                    builder.addStroke(GestureDescription.StrokeDescription(path, s.startMs, s.durationMs))
                }
                builder.build()
            }.getOrNull() ?: return false
        // A gesture whose callback never comes (the service torn down mid-stroke) must not stall every later input.
        return withTimeoutOrNull(end + CALLBACK_GRACE_MS) {
            suspendCancellableCoroutine { cont ->
                val callback =
                    object : GestureResultCallback() {
                        override fun onCompleted(gestureDescription: GestureDescription?) {
                            if (cont.isActive) cont.resume(true)
                        }

                        override fun onCancelled(gestureDescription: GestureDescription?) {
                            if (cont.isActive) cont.resume(false)
                        }
                    }
                val dispatched = runCatching { dispatchGesture(description, callback, null) }.getOrDefault(false)
                // It cancelled any held touch on screen, whose late callback must not pump a segment over it.
                if (dispatched) liveTouch.abandon()
                if (!dispatched && cont.isActive) cont.resume(false)
            }
        } ?: false
    }

    private fun touch(command: ControlCommand.Touch): Boolean {
        liveTouch.onTouch(command.phase, command.x, command.y)
        return true
    }

    private fun pathOf(segment: TouchSegment): Path {
        val path = Path().apply { moveTo(segment.fromX, segment.fromY) }
        if (segment.toX != segment.fromX || segment.toY != segment.fromY) path.lineTo(segment.toX, segment.toY)
        return path
    }

    private fun dispatchStroke(stroke: GestureDescription.StrokeDescription, done: (Boolean) -> Unit): Boolean {
        val description = GestureDescription.Builder().addStroke(stroke).build()
        val callback =
            object : GestureResultCallback() {
                override fun onCompleted(gestureDescription: GestureDescription?) = done(true)

                override fun onCancelled(gestureDescription: GestureDescription?) = done(false)
            }
        return dispatchGesture(description, callback, null)
    }

    private fun global(action: GlobalAction): Boolean = performGlobalAction(globalActionId(action))

    private fun key(key: NamedKey, meta: Int): Boolean {
        val method = inputMethod ?: return false
        val connection = method.currentInputConnection ?: return false
        if (key == NamedKey.ENTER && meta == 0) {
            val options = method.currentInputEditorInfo?.imeOptions ?: 0
            val action = options and EditorInfo.IME_MASK_ACTION
            val declared = action != EditorInfo.IME_ACTION_NONE && action != EditorInfo.IME_ACTION_UNSPECIFIED
            if (declared && (options and EditorInfo.IME_FLAG_NO_ENTER_ACTION) == 0) {
                connection.performEditorAction(action)
                return true
            }
        }
        val code = keyCode(key)
        val state = metaState(meta)
        val now = SystemClock.uptimeMillis()
        connection.sendKeyEvent(KeyEvent(now, now, KeyEvent.ACTION_DOWN, code, 0, state))
        connection.sendKeyEvent(KeyEvent(now, SystemClock.uptimeMillis(), KeyEvent.ACTION_UP, code, 0, state))
        return true
    }

    private fun text(text: String): Boolean {
        val connection = inputMethod?.currentInputConnection ?: return false
        connection.commitText(text, 1, null)
        return true
    }

    companion object {
        private const val CALLBACK_GRACE_MS = 2_000L

        // A lift is at most two segments away; past this the other gesture goes anyway and cancels the touch.
        private const val LIFT_WAIT_MS = 250L
        private const val LIFT_POLL_MS = 5L

        @Volatile
        private var instance: RemexControlService? = null
        private val _connected = MutableStateFlow(false)

        /** True between Android binding the service and unbinding it (force stop, crash, the user turning it off). */
        val connected: StateFlow<Boolean> = _connected.asStateFlow()

        /** True while a field has started input, so keys and text have somewhere to go. */
        fun typingReady(): Boolean {
            val method = instance?.inputMethod ?: return false
            return method.currentInputStarted && method.currentInputConnection != null
        }

        /**
         * Returns only once a gesture's callback has fired, because a new dispatchGesture cancels one in flight. A
         * touch returns at once: the held touch paces its own segments. Main thread.
         */
        suspend fun perform(command: ControlCommand): Boolean {
            val service = instance ?: return false
            return when (command) {
                is ControlCommand.Gesture -> service.gesture(command.strokes)
                is ControlCommand.Global -> service.global(command.action)
                is ControlCommand.Key -> service.key(command.key, command.meta)
                is ControlCommand.Text -> service.text(command.text)
                is ControlCommand.Touch -> service.touch(command)
            }
        }

        /** Lifts the PC's held touch where it is; nothing when none is held. Main thread. */
        fun releaseTouch() {
            instance?.liveTouch?.release()
        }

        // minSdk 34 is above every action here (ALL_APPS needs 31), so none needs a version check.
        internal fun globalActionId(action: GlobalAction): Int =
            when (action) {
                GlobalAction.BACK -> AccessibilityService.GLOBAL_ACTION_BACK
                GlobalAction.HOME -> AccessibilityService.GLOBAL_ACTION_HOME
                GlobalAction.RECENTS -> AccessibilityService.GLOBAL_ACTION_RECENTS
                GlobalAction.NOTIFICATIONS -> AccessibilityService.GLOBAL_ACTION_NOTIFICATIONS
                GlobalAction.LOCK -> AccessibilityService.GLOBAL_ACTION_LOCK_SCREEN
                GlobalAction.ALL_APPS -> AccessibilityService.GLOBAL_ACTION_ACCESSIBILITY_ALL_APPS
            }

        private fun keyCode(key: NamedKey): Int =
            when (key) {
                NamedKey.ENTER -> KeyEvent.KEYCODE_ENTER
                NamedKey.BACKSPACE -> KeyEvent.KEYCODE_DEL
                NamedKey.DELETE -> KeyEvent.KEYCODE_FORWARD_DEL
                NamedKey.ARROW_LEFT -> KeyEvent.KEYCODE_DPAD_LEFT
                NamedKey.ARROW_RIGHT -> KeyEvent.KEYCODE_DPAD_RIGHT
                NamedKey.ARROW_UP -> KeyEvent.KEYCODE_DPAD_UP
                NamedKey.ARROW_DOWN -> KeyEvent.KEYCODE_DPAD_DOWN
                NamedKey.TAB -> KeyEvent.KEYCODE_TAB
                NamedKey.ESCAPE -> KeyEvent.KEYCODE_ESCAPE
            }

        // Wire bits: 1 Shift, 2 Ctrl, 4 Alt.
        private fun metaState(meta: Int): Int {
            var state = 0
            if ((meta and 1) != 0) state = state or KeyEvent.META_SHIFT_ON or KeyEvent.META_SHIFT_LEFT_ON
            if ((meta and 2) != 0) state = state or KeyEvent.META_CTRL_ON or KeyEvent.META_CTRL_LEFT_ON
            if ((meta and 4) != 0) state = state or KeyEvent.META_ALT_ON or KeyEvent.META_ALT_LEFT_ON
            return state
        }
    }
}
