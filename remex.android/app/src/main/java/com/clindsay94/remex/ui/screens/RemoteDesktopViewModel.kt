package com.clindsay94.remex.ui.screens

import android.app.Application
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.util.Base64
import android.util.Log
import androidx.compose.runtime.LongState
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.clindsay94.remex.ConnectionActivity
import com.clindsay94.remex.RemexClientManager
import com.clindsay94.remex.RemexCoreClient
import com.clindsay94.remex.R
import com.clindsay94.remex.data.SettingsManager
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import org.json.JSONObject

private const val TAG = "RemoteDesktopVM"

/** Separates code, optional argument and English fallback in a coded desktop error. */
private const val ERROR_CODE_DELIMITER = '\u001F'

/**
 * Wire error codes the host tags onto a remote-desktop `errorText` (RemEx-728, RemEx-nl0z).
 *
 * Mirrors `Remex.Core.Models.DesktopErrorCodes` VERBATIM. These travel inside the existing
 * `errorText` field as `"code<delim>arg<delim>englishFallback"` ([ERROR_CODE_DELIMITER]) and are
 * protocol tokens, not prose — duplicated here because the two sides do not share a build, the
 * same reason `FileConflictCodes` (service/FileConflictPolicy.kt) duplicates its own host-side
 * enum.
 */
private object DesktopErrorCodes {
    const val CAPTURE_UNAVAILABLE = "capture_unavailable"
    const val CAPTURE_STOPPED = "capture_stopped"
    const val TARGET_UNAVAILABLE = "target_unavailable"
    const val TARGET_SWITCH_UNSUPPORTED = "target_switch_unsupported"
    const val RUNTIME_UNAVAILABLE = "runtime_unavailable"

    /** Raised client-side (RemEx-nl0z), not sent by the host — see [isConnectFailure]. */
    const val CONNECT_TIMEOUT = "connect_timeout"

    /** Raised client-side (RemEx-nl0z), not sent by the host — see [isConnectFailure]. */
    const val HANDSHAKE_TIMEOUT = "handshake_timeout"

    /**
     * The host is discarding our input while the stream itself is fine (RemEx-iaxc). Matched
     * BEFORE the localizing `when` in `localizeDesktopError`, by [isInputUnavailableError], to
     * keep it off the fatal error path entirely.
     */
    const val INPUT_UNAVAILABLE = "input_unavailable"

    /**
     * The PC user pressed Stop (RemEx-vvzv5). Final: matched by [isStoppedByHostError] before the
     * reconnecting path. Because we advertise `supportsStopNotice`, the PC tells us in-band and does
     * not hold our next start.
     */
    const val STOPPED_BY_HOST = "stopped_by_host"
}

/**
 * True when the PC stopped the screen view on purpose (RemEx-vvzv5). The generic error path retries
 * with backoff, which would undo the PC user's Stop and then loop on the PC's refusals, so this one
 * must end streaming instead. Top-level so it is testable without an Android runtime; the code is a
 * cross-language contract with `DesktopErrorCodes.StoppedByHost`, pinned on both sides.
 */
internal fun isStoppedByHostError(errorText: String?): Boolean =
        errorText?.substringBefore(ERROR_CODE_DELIMITER) == DesktopErrorCodes.STOPPED_BY_HOST

/**
 * True when a coded desktop error is the advisory "the PC is discarding your input" (RemEx-iaxc).
 *
 * **A TOP-LEVEL FUNCTION SO IT CAN BE TESTED WITHOUT AN ANDROID RUNTIME.** The code it matches,
 * [DesktopErrorCodes.INPUT_UNAVAILABLE], is a cross-language contract with
 * `DesktopErrorCodes.InputUnavailable` on the host, duplicated here because the two do not share a
 * build. If they ever drift, this returns false, the message falls through to the fatal handler
 * that clears `isStreaming` and reconnects, and a declined permission prompt turns into a reconnect
 * loop that blanks a healthy picture once per input event — worse than the silent bug this fixes.
 * Both sides are pinned by tests for that reason.
 */
internal fun isInputUnavailableError(errorText: String?): Boolean =
        errorText?.substringBefore(ERROR_CODE_DELIMITER) == DesktopErrorCodes.INPUT_UNAVAILABLE

/**
 * Wire literal for the user-initiated "ask again" that re-arms the PC's input-permission prompt
 * (RemEx-5bwpv). Phone -> PC, no payload. A cross-language contract with the host the same way
 * [DesktopErrorCodes.INPUT_UNAVAILABLE] is: the two sides do not share a build, so a rename on either end
 * silently breaks the retry instead of failing to compile. Internal, like [isInputUnavailableError],
 * so the unit test can pin it directly.
 */
internal const val DESKTOP_INPUT_PERMISSION_RETRY = "desktop_input_permission_retry"

/** Frame-arrival watchdog poll interval and stall threshold (RemEx-5t4). */
private const val FRAME_WATCHDOG_POLL_MS = 1000L
private const val FRAME_STALL_TIMEOUT_MS = 7000L

/** Minimum gap between fps StateFlow writes; the overlay only needs ~1 Hz (perf P0-16). */
private const val FPS_PUBLISH_INTERVAL_MS = 1000L

/**
 * Decode-progress escalation thresholds (RemEx-vj7b): frames are ARRIVING but nothing has decoded —
 * the arrival watchdog above cannot see this state because it resets on every arriving frame, even
 * ones the decoder can't use (missed SPS/PPS+IDR, the black-start race). First nudge the host for a
 * keyframe, then automate the user's manual fix — a full stop+restart, exactly what switching
 * monitors away and back does — bounded so a genuinely broken decode path can't restart-loop.
 */
private const val DECODE_STALL_KEYFRAME_MS = 4000L
private const val DECODE_STALL_RESTART_MS = 9000L
private const val MAX_DECODE_STALL_RESTARTS = 2

/**
 * Virtual-key codes for the latching PC-key modifiers on the "PC keys" bar (RemEx-yi8o).
 * `internal` (not `private`) so [RemoteDesktopChordTest] can assert directly against the real
 * constant set rather than a hand-copied literal that could silently drift (RemEx-9krr).
 */
internal const val VK_SHIFT = 16
internal const val VK_CTRL = 17
internal const val VK_ALT = 18
internal const val VK_WIN = 91
/** VK_RMENU — right-Alt only, distinct from generic VK_ALT (RemEx-9krr). */
internal const val VK_ALTGR = 165
internal val MODIFIER_VIRTUAL_KEY_CODES = setOf(VK_SHIFT, VK_CTRL, VK_ALT, VK_WIN, VK_ALTGR)

data class RemoteDesktopCapabilityState(
        val supportsRemoteDesktop: Boolean = true,
        val unavailableReason: String? = null,
        val supportsCursorQuery: Boolean = false,
        val supportsAdvancedWindowControl: Boolean = false,
        /**
         * Whether the host can actually inject input, as opposed to merely stream (RemEx-q9zw).
         *
         * DEFAULTS TO TRUE, UNLIKE ITS SIBLINGS, AND THAT IS DELIBERATE. The others are opt-in
         * features whose absence means "this host is too old to offer it", so defaulting them false
         * is right. This one is a REFUSAL: the host only ever reports false to say it cannot inject.
         * Defaulting it false would mean any host that omits the key loses all input, turning a
         * missing field into a bricked session. Absence therefore means "assume yes", which is
         * exactly today's behaviour.
         *
         * ONLY ONE THING CAN PRODUCE AN ABSENT KEY, and a first draft of this comment named two. The
         * property is a non-nullable bool serialized with WhenWritingNull, so every host that has it
         * emits it, false included; the only omitter is a build predating the field. A truncated
         * payload does NOT arrive here - it throws in JSONObject() and lands in the collector's
         * catch, which sets this false explicitly.
         */
        val supportsInputSimulation: Boolean = true,
        val inputBackend: String? = null,
        val windowBackend: String? = null
)

/**
 * Parses the host capability payload.
 *
 * Split out of the collector so it can be tested. The gate it feeds decides whether input reaches
 * the host at all, and the interesting cases - a key that is absent versus one explicitly false -
 * are exactly the ones that never occur on the developer's own machine (RemEx-q9zw).
 *
 * Deliberately still THROWS on a malformed payload rather than returning a default: the collector's
 * catch already handles that, and it sets a strictly safer state than this function could, having
 * the Application context needed for the user-facing reason string.
 */
internal fun parseHostCapabilities(hostInfoJson: String): RemoteDesktopCapabilityState {
    val json = JSONObject(hostInfoJson)
    return RemoteDesktopCapabilityState(
            supportsRemoteDesktop = json.optBoolean("supportsRemoteDesktop", false),
            supportsCursorQuery = json.optBoolean("supportsCursorQuery", false),
            supportsAdvancedWindowControl = json.optBoolean("supportsAdvancedWindowControl", false),
            supportsInputSimulation = json.optBoolean("supportsInputSimulation", true),
            inputBackend = json.optString("inputBackend").takeIf { it.isNotBlank() },
            windowBackend = json.optString("windowControlBackend").takeIf { it.isNotBlank() },
            unavailableReason =
                    json.optString("remoteDesktopUnavailableReason").takeIf { it.isNotBlank() }
    )
}

/**
 * Frame-rate ceiling shared with the host via DesktopConfig.MaxTargetFps. The FPS slider's top stop
 * ("Unlimited") maps to this value: it exceeds every consumer display's refresh and the host encoder
 * is throughput-bound below it at real resolutions, so it is effectively uncapped while the host frame
 * pacer stays safe. Hosts predating this bump clamp it straight back to 120, so sending it is safe.
 */
const val DESKTOP_MAX_FPS = 360

/** Highest frame rate the FPS slider shows as a concrete number; one stop above it selects "Unlimited". */
const val DESKTOP_FPS_PACED_MAX = 240

data class RemoteDesktopConfigState(
        val quality: Int = 95,
        val targetFps: Int = 120,
        val scale: Float = 0.5f,
        val codec: String = "H264",
        val preset: DesktopPreset = DesktopPreset.SMOOTH_SHARP,
        /**
         * Lets the host drive the capture scale to hold the target FPS (Phase 5 adaptive scale,
         * `DesktopConfig.AdaptiveScale`). Off by default: each host scale step changes the stream's
         * resolution, which rebuilds this client's decoder surface (a brief hitch). Live-check D3.
         */
        val adaptiveScale: Boolean = false
)

/**
 * The stream-setting fields of a `desktop_config` payload. Key names are the core's
 * `DesktopConfig` `[JsonPropertyName]`s (remex.core/Models/DesktopConfig.cs); `adaptiveScale` is
 * always sent explicitly so the host never falls back to its own default rule.
 */
internal fun putDesktopStreamSettings(json: JSONObject, state: RemoteDesktopConfigState) {
    json.put("quality", state.quality)
    json.put("scale", state.scale)
    json.put("targetFps", state.targetFps)
    json.put("codec", state.codec)
    json.put("adaptiveScale", state.adaptiveScale)
}

/**
 * Named {quality, targetFps, scale} bundles for the remote-desktop stream (RemEx-vj31). CUSTOM has
 * no fixed bundle — selecting it just reveals the raw sliders and leaves the current values as-is.
 */
enum class DesktopPreset(val id: String) {
        UNLIMITED("unlimited"),
        SMOOTH_SHARP("smooth_sharp"),
        BALANCED("balanced"),
        DATA_SAVER("data_saver"),
        CUSTOM("custom");

        companion object {
                fun fromId(id: String): DesktopPreset = entries.find { it.id == id } ?: SMOOTH_SHARP
        }
}

data class DesktopPresetBundle(
        val preset: DesktopPreset,
        val quality: Int,
        val targetFps: Int,
        val scale: Float
)

/**
 * The four fixed presets in display order. Capture SCALE is the real FPS lever — host encode time
 * scales with pixel count — so scale 0.5 reliably sustains 120fps while scale 1.0 caps well below
 * it on a full-res monitor. Unlimited deliberately requests the uncapped/full-res bundle that can't
 * actually sustain its own target; that mismatch is what the overflow warning explains.
 */
val DESKTOP_PRESET_BUNDLES =
        listOf(
                DesktopPresetBundle(DesktopPreset.UNLIMITED, quality = 100, targetFps = DESKTOP_MAX_FPS, scale = 1.0f),
                DesktopPresetBundle(DesktopPreset.SMOOTH_SHARP, quality = 95, targetFps = 120, scale = 0.5f),
                DesktopPresetBundle(DesktopPreset.BALANCED, quality = 85, targetFps = 60, scale = 0.75f),
                DesktopPresetBundle(DesktopPreset.DATA_SAVER, quality = 60, targetFps = 30, scale = 0.65f)
        )

/**
 * The string stored for a chosen display — deliberately NOT its [DisplayTargetOption.token].
 *
 * A token embeds `displayId`, which the host renumbers whenever monitors change, so storing one
 * means the remembered monitor silently becomes a different physical screen after a replug. It
 * fails QUIETLY, because the stored value still resolves — it just resolves to the wrong thing.
 * The host supplies a stable `persistentDisplayKey` for exactly this (RemEx-zftu).
 *
 * THE `monitorkey:` PREFIX IS WHAT MAKES THIS SAFE TO SHIP. Values written by earlier builds are
 * `monitor:<displayId>`, and they must never be read as a persistent key. Under the new prefix
 * they simply fail to match, and the selection falls through to the primary display — the correct
 * handling of "we no longer know which monitor you meant". Silently reinterpreting them would
 * reintroduce the bug wearing a different hat.
 */
internal fun rememberedTargetFor(option: DisplayTargetOption): String = when {
    option.captureMode == "VirtualDesktop" -> "virtual"
    // Older host with no stable key: remember nothing rather than remember the wrong thing.
    option.persistentKey.isNullOrBlank() -> ""
    else -> "monitorkey:${option.persistentKey}"
}

/** Does [option] correspond to the stored choice [remembered]? */
internal fun matchesRememberedTarget(option: DisplayTargetOption, remembered: String): Boolean = when {
    remembered.isBlank() -> false
    remembered == "virtual" -> option.captureMode == "VirtualDesktop"
    remembered.startsWith("monitorkey:") ->
            !option.persistentKey.isNullOrBlank() &&
                    option.persistentKey == remembered.removePrefix("monitorkey:")
    // Legacy "monitor:<displayId>" and anything else unrecognised: deliberately no match.
    else -> false
}

/**
 * The capture modes a host says it can serve, from its display catalog.
 *
 * Absent or unparseable means the EMPTY set rather than "everything": a host that did not say cannot
 * be assumed to support anything, and offering a target it will refuse is worse than offering none —
 * the picker then shows choices that simply fail, with nothing explaining why (RemEx-e1x4).
 */
internal fun supportedCaptureModes(catalog: JSONObject): Set<String> {
    val modes = catalog.optJSONArray("supportedCaptureModes") ?: return emptySet()
    return (0 until modes.length())
            .mapNotNull { modes.optString(it).takeIf { mode -> mode.isNotBlank() } }
            .toSet()
}

/**
 * Whether to offer per-monitor targets.
 *
 * This was unconditional while the whole-desktop option was already gated, so a host advertising only
 * VirtualDesktop — which the fallback catalog does, because it could not enumerate outputs at all —
 * still got a monitor picker whose every entry the host would reject (RemEx-e1x4).
 */
internal fun offersMonitorTargets(modes: Set<String>): Boolean = "Monitor" in modes

/**
 * Whether to offer the combined "both screens" target.
 *
 * Needs more than one display as well as host support: combining one screen with nothing is a target
 * identical to that screen, under a name suggesting otherwise.
 */
internal fun offersVirtualTarget(modes: Set<String>, displayCount: Int): Boolean =
        "VirtualDesktop" in modes && displayCount > 1

/** One host cursor position sample, streamed rather than held in composition (RemEx-zc9r). */
data class HostCursorSample(val x: Float, val y: Float, val visible: Boolean)

/**
 * A selectable remote-display target for the current catalog.
 *
 * Deliberately has TWO identities. [token] selects within this session; [persistentKey] is what may
 * be stored across sessions. Conflating them is what RemEx-ynur fixed.
 */
data class DisplayTargetOption(
        /**
         * SESSION-SCOPED identity, for selection within this catalog only. It embeds displayId, which
         * the host renumbers whenever monitors are added, removed or replugged, so persisting it
         * makes the user's remembered monitor silently become a different screen. Store
         * [persistentKey] instead (RemEx-ynur).
         */
        val token: String,
        val label: String,
        val captureMode: String, // "VirtualDesktop" | "Monitor"
        val displayId: String?,
        val isPrimary: Boolean,
        /**
         * The host's `persistentDisplayKey` for this monitor (RemEx-zftu) — more stable than
         * [token], not a guarantee. The host documents its own limits: it survives reboots and
         * same-port replugs but not a port change, and cannot tell two IDENTICAL panels apart when
         * they are swapped. Null for the virtual desktop, and null when the host is too old to send
         * one, in which case the choice is deliberately NOT remembered rather than remembered
         * wrongly.
         */
        val persistentKey: String? = null
)

data class DesktopWindowModel(
        val id: String,
        val title: String,
        val className: String? = null,
        val desktopNumber: Int? = null,
        val isActive: Boolean = false
)

/**
 * Latch state of a PC-key modifier on the "PC keys" bar (RemEx-yi8o). OFF: inactive, no effect.
 * ARMED: applies to the very next non-modifier key sent via [RemoteDesktopViewModel.sendKeyPress],
 * then auto-releases back to OFF. LOCKED: held physically down on the host (keyDown already sent)
 * until the chip is cycled back around to OFF.
 */
enum class ModifierState { OFF, ARMED, LOCKED }

class RemoteDesktopViewModel(application: Application) : AndroidViewModel(application) {

    private val settingsManager = SettingsManager(application)

    private var hostScreenWidth: Int = 1920
    private var hostDesktopLeft: Int = 0
    private var hostDesktopTop: Int = 0
    private var hostScreenHeight: Int = 1080

    /** Reusable BitmapFactory options to reduce allocation pressure. */
    private val decodeOptions =
            BitmapFactory.Options().apply {
                inMutable = true
                inPreferredConfig = Bitmap.Config.RGB_565 // Half the memory of ARGB_8888
            }

    /** Previous frame bitmap kept for inBitmap reuse (avoids GC churn). */
    private var reusableBitmap: Bitmap? = null

    /**
     * The bitmap on screen — the INSTANCE, not a per-frame wrapper.
     *
     * This used to be a `DesktopFrame(bitmap, timestamp = nanoTime())`, and the timestamp existed
     * only to defeat StateFlow's equality check: inBitmap reuse means the same Bitmap object comes
     * back from every decode, so an unwrapped flow would drop the emission. Defeating that check is
     * what cost the screen a full recomposition per frame at 30-60 fps, for a value whose one use was
     * `?.bitmap`. Being dropped as equal is now the DESIRED behaviour — composition should only wake
     * when the instance actually changes, which happens on a geometry change — and repainting is
     * handled by [frameTick] in the draw phase instead (RemEx-9esj).
     */
    private val _currentBitmap = MutableStateFlow<Bitmap?>(null)
    val currentBitmap: StateFlow<Bitmap?> = _currentBitmap.asStateFlow()

    /**
     * Counts decoded MJPEG frames, as Compose state rather than a flow, so the remote-desktop Canvas
     * can subscribe to it from its DRAW lambda alone (RemEx-9esj).
     *
     * A snapshot read inside a draw lambda invalidates only the draw phase. Read the same value in
     * composition instead and every frame recomposes the whole screen — which is exactly what was
     * happening: the frame wrapper stamped a fresh nanoTime per frame purely so StateFlow did not
     * discard it as equal (the bitmap is reused in place, so the instance never changes), that
     * timestamp was passed down as a composable parameter, and although nothing in the body still
     * read it, changing it recomposed everything 30-60 times a second.
     *
     * It is therefore LOAD-BEARING for repaints: nothing else the draw lambda reads changes between
     * frames, because the bitmap instance is identical. Stop incrementing this and the video freezes
     * while the stream keeps running.
     */
    private val _frameTick = mutableLongStateOf(0L)
    val frameTick: LongState = _frameTick

    private val _isStreaming = MutableStateFlow(false)
    val isStreaming: StateFlow<Boolean> = _isStreaming.asStateFlow()

    /**
     * The host cursor as ONE value, published in a single assignment.
     *
     * The position and the visibility used to be three separate flows, and a consumer that needed all
     * three had to `combine` them — which can emit up to three times per packet and can hand out torn
     * intermediates (a new X with an old Y). Composition used to hide that by batching per frame; a
     * flow collector does not. One flow, one write, one emission per packet, no tearing possible
     * (RemEx-zc9r).
     */
    private val _hostCursor = MutableStateFlow(HostCursorSample(-1f, -1f, false))
    val hostCursor: StateFlow<HostCursorSample> = _hostCursor.asStateFlow()

    // Last known position, kept so a visibility-only update does not have to invent coordinates.
    // Sentinel -1f means "not yet reported" so (0,0) is a valid visible position. Not exposed:
    // consumers read [hostCursor], which carries both axes and visibility as one value.
    private val _hostCursorX = MutableStateFlow(-1f)
    private val _hostCursorY = MutableStateFlow(-1f)

    // Cursor visibility is tracked separately from position. We must NOT encode "hidden" as a
    // negative coordinate: a monitor positioned left of/above the primary has legitimately
    // negative virtual-desktop coordinates, so a -1 sentinel collides with a real cursor there
    // (it silently vanished on such secondary displays). The host reports visibility explicitly
    // (IsCursorInRegion), so we carry that flag through and let the overlay gate on it.
    private val _hostCursorVisible = MutableStateFlow(false)
    val hostCursorVisible: StateFlow<Boolean> = _hostCursorVisible.asStateFlow()

    // Native cursor overlay: the host streams the real cursor SHAPE (BGRA bitmap) keyed by a shape
    // serial, plus lightweight desktop_cursor_state position/visibility updates that reference the
    // active serial. The client decodes the shape once and draws it at the live position.
    private val _cursorShapeBitmap = MutableStateFlow<ImageBitmap?>(null)
    val cursorShapeBitmap: StateFlow<ImageBitmap?> = _cursorShapeBitmap.asStateFlow()

    private val _cursorHotspotX = MutableStateFlow(0)
    val cursorHotspotX: StateFlow<Int> = _cursorHotspotX.asStateFlow()

    private val _cursorHotspotY = MutableStateFlow(0)
    val cursorHotspotY: StateFlow<Int> = _cursorHotspotY.asStateFlow()

    private data class CursorShapeEntry(val bitmap: ImageBitmap, val hotspotX: Int, val hotspotY: Int)

    // Decoded shapes cached by serial; cursor-state messages pick the active one. Touched from two
    // collector coroutines, so the cache is synchronized. LRU-capped and cleared on stop, disconnect
    // and display switch: the host mints a new serial per shape change, so an uncapped map grew for
    // the whole session (perf audit P0-20).
    private val cursorShapeCache = CursorShapeCache<CursorShapeEntry>()
    @Volatile private var activeCursorShapeSerial = -1L

    /**
     * Off the main thread, but STRICTLY ONE AT A TIME.
     *
     * Every send from this view model — input, pointer batches, config, queries, keyframe requests —
     * used to launch on plain `Dispatchers.IO`, a 64-thread dispatcher, so each send raced the others
     * through JSON build and JNI marshalling and could reach the native side in any order.
     *
     * That is not a subtle problem here, because [sendKeyEvent] sends one message per event and a
     * keystroke is several. Ctrl+Shift+C is SIX ordered messages — keyDown Ctrl, keyDown Shift,
     * keyDown C, keyUp C, keyUp Shift, keyUp Ctrl — and any permutation was reachable. Two of them
     * are bad in ways the user cannot undo from the phone: a modifier keyUp arriving before the key's
     * keyDown sends a plain `c` instead of the copy they asked for, and a modifier keyUp that lands
     * before its own keyDown leaves the modifier PHYSICALLY HELD DOWN on the host, turning every
     * subsequent keystroke into a chord until they walk over to the PC. It also desyncs
     * [physicallyDownModifiers], which believes it released a modifier the host still holds.
     *
     * `limitedParallelism(1)` keeps all that work off the main thread while restoring FIFO submission
     * order. This is the UPSTREAM half of the guarantee: RemEx-krvz made the native side preserve
     * whatever order it is handed, and this is what makes the order it is handed the order the user
     * actually acted in. Neither half is sufficient alone. (RemEx-7rq3)
     *
     * TWO LIMITS WORTH KNOWING. FIFO holds up to a body's first SUSPENSION POINT — six of the seven
     * have none, but `restartStreamWithCurrentTarget` has a `delay`, so its stop and start are not
     * atomic and other sends interleave between them. That is deliberate: pinning the queue for the
     * duration would stall input for no benefit.
     *
     * And not every send goes through here. `actuallyStartStreaming`, `stopStreaming` and
     * `pushConfigIfStreaming` send inline on their caller's thread rather than launching, so they are
     * ordered against each other but not against these. Converting them would turn synchronous calls
     * into asynchronous ones their callers were not written for. `pushConfigIfStreaming` does not
     * matter (capture config is idempotent state, not an ordered event), but `stopStreaming` does —
     * see RemEx-e2p4.
     *
     * DECLARED HERE, ABOVE `init`, AND IT MUST STAY ABOVE IT. Kotlin runs initialisers in declaration
     * order, and `init` reaches `requestDisplayCatalog` synchronously — `viewModelScope` is
     * `Main.immediate`, so its collector runs inline in the constructor and a StateFlow delivers its
     * current value before suspending. Declared below `init`, this is still null at that point and
     * the screen dies with an NPE in its constructor. `Dispatchers.IO` was an object, so the old code
     * could not hit this; no build gate catches it.
     */
    @OptIn(kotlinx.coroutines.ExperimentalCoroutinesApi::class)
    private val sendDispatcher = Dispatchers.IO.limitedParallelism(1)

    /**
     * Queue feeding the single pointer-batch sender, replacing a coroutine launch per MotionEvent.
     */
    /*
     * The stylus path is unthrottled by design - fidelity beats bandwidth for inking - so it called
     * sendPointerBatch on every event, and every call did `viewModelScope.launch(sendDispatcher)`.
     * That is a Job, a continuation and a dispatch per event, thousands per second during a stroke,
     * producing GC pressure exactly when latency is what the user feels (RemEx-ugvo).
     *
     * ORDER IS PRESERVED, which is the property that matters: sendDispatcher is
     * limitedParallelism(1), so the launches were already serialized through one thread, and a
     * channel with one consumer on that same dispatcher serializes them identically.
     *
     * UNLIMITED rather than a bounded buffer, deliberately. A bounded channel would have to drop or
     * suspend, and dropping loses stroke fidelity - the exact thing this path exists to protect.
     * It is not a new risk: the per-event launches queued without bound on the same single thread,
     * so the backlog behaviour under a stalled JNI call is what it always was.
     */
    private val pointerBatchQueue = Channel<String>(Channel.UNLIMITED)
    private val pointerSenderStarted = AtomicBoolean(false)

    /**
     * Perf audit P2-10: `sendInput` (mouse move/scroll/click/key) used the same per-event
     * `viewModelScope.launch(sendDispatcher)` shape RemEx-ugvo already replaced for the stylus path
     * above — a Job, a continuation and a dispatch per event, at mouse-move rates during a drag.
     * Same fix, same pattern: one consumer draining an unbounded channel on the SAME sendDispatcher.
     * UNLIMITED for the same reason as pointerBatchQueue - a bounded channel would have to drop or
     * suspend, and dropping a mouse-move or (worse) a keyDown/keyUp half of a chord is worse than
     * the GC pressure this exists to remove.
     *
     * A SEPARATE channel from pointerBatchQueue, not the same one, because the two carry different
     * wire shapes to different JNI entry points (`SendMessage` with a `desktop_input` envelope here,
     * `SendDesktopPointerBatch` there) - merging them would need a tagged union just to get back to
     * where two channels already are. NOT A STRICT ORDERING GUARANTEE ACROSS THE TWO CHANNELS: each
     * consumer drains everything already queued before yielding, so once either one wakes it can run
     * ahead of work queued on the other in the meantime - true in both directions, and true of the
     * pre-fix code too (the pointer consumer already had this property; this just gives the input
     * consumer the same one). Ordering WITHIN inputQueue itself is strict FIFO, which is what
     * RemEx-7rq3 actually needs (a keyDown must never pass its own keyUp). Nothing sends stylus and
     * keyboard/mouse events where their order relative to EACH OTHER matters (verified against
     * RemoteDesktopScreen.kt's stylus handler, review round 1).
     */
    private val inputQueue = Channel<String>(Channel.UNLIMITED)
    private val inputSenderStarted = AtomicBoolean(false)

    private val _capabilityState = MutableStateFlow(RemoteDesktopCapabilityState())
    val capabilityState: StateFlow<RemoteDesktopCapabilityState> = _capabilityState.asStateFlow()

    private val _desktopError = MutableStateFlow<String?>(null)
    val desktopError: StateFlow<String?> = _desktopError.asStateFlow()

    /**
     * Set when the PC says it is discarding our input, or null when input is believed to work
     * (RemEx-iaxc).
     *
     * **SEPARATE FROM [desktopError] BECAUSE THIS ONE IS NOT FATAL, AND ROUTING IT THERE WOULD BE
     * WORSE THAN THE BUG.** Everything arriving on `desktopErrors` clears `_isStreaming` and calls
     * `attemptReconnect()`. The host raises this one while the video stream is perfectly healthy —
     * only input is dead — so taking that path would blank a working picture, reconnect, re-trigger
     * the very permission dialog the user just declined, and do it again on the next event.
     *
     * The picture keeps running and this is shown over it, because a remote desktop you can watch but
     * not control is still worth seeing, and the user needs to be told which half stopped.
     */
    private val _inputUnavailable = MutableStateFlow<String?>(null)
    val inputUnavailable: StateFlow<String?> = _inputUnavailable.asStateFlow()

    /**
     * Confirmation that [retryInputPermission] fired, shown as a transient overlay the same way
     * [screenshotStatus] is (RemEx-5bwpv). Separate from [inputUnavailable] because that one is
     * persistent — it says input is still dead — while this is a brief "message sent" pill that
     * auto-clears whether or not the user ends up accepting the prompt.
     */
    private val _inputRetryNotice = MutableStateFlow<String?>(null)
    val inputRetryNotice: StateFlow<String?> = _inputRetryNotice.asStateFlow()

    private val _windowResults = MutableStateFlow<List<DesktopWindowModel>>(emptyList())
    val windowResults: StateFlow<List<DesktopWindowModel>> = _windowResults.asStateFlow()

    private val _windowActionError = MutableStateFlow<String?>(null)
    val windowActionError: StateFlow<String?> = _windowActionError.asStateFlow()

    /**
     * Outcome of the most recent screenshot request, or null when there is nothing to say (RemEx-byij).
     *
     * Shown as a transient pill overlaid on the video rather than a snackbar. This screen's only
     * `SnackbarHost` is declared INSIDE the settings ModalBottomSheet (RemEx-vj31), so a snackbar
     * posted from the toolbar would be invisible unless that sheet happened to be open — and the
     * button is reachable in fullscreen, where an overlay is what actually renders. The screen owns
     * where it goes and why; see the block that draws it.
     */
    private val _screenshotStatus = MutableStateFlow<String?>(null)
    val screenshotStatus: StateFlow<String?> = _screenshotStatus.asStateFlow()

    private val _modifierStates = MutableStateFlow<Map<Int, ModifierState>>(emptyMap())
    /** Latch state of each PC-key modifier, keyed by virtual-key code. Absent from the map == OFF. */
    val modifierStates: StateFlow<Map<Int, ModifierState>> = _modifierStates.asStateFlow()

    /** Modifiers currently held physically down on the host (keyDown sent, no keyUp yet) (RemEx-yi8o). */
    private val physicallyDownModifiers = mutableSetOf<Int>()

    private val frameTimestampsMs = ArrayDeque<Long>()
    private val _fps = MutableStateFlow(0f)
    val fps: StateFlow<Float> = _fps.asStateFlow()

    /**
     * Publishes a freshly decoded frame. The two steps are bundled deliberately: [_frameTick] is what
     * makes the Canvas repaint, so a decode path that set [_currentBitmap] without it would leave the
     * picture frozen with no error anywhere (RemEx-9esj). Assigning the same instance is a no-op for
     * the flow by design; the tick is what tells the draw phase there are new pixels in it.
     */
    private fun publishDecodedFrame(decoded: Bitmap) {
        _currentBitmap.value = decoded
        _frameTick.longValue++
        recordFrameTimestamp()
    }

    private fun recordFrameTimestamp() {
        val now = System.currentTimeMillis()
        frameTimestampsMs.addLast(now)
        while (frameTimestampsMs.size > 1 && now - frameTimestampsMs.first() > 2000L) {
            frameTimestampsMs.removeFirst()
        }
        if (frameTimestampsMs.size >= 2) {
            val elapsedSec = (now - frameTimestampsMs.first()) / 1000f
            // The window above is maintained every frame so the rate stays accurate, but the StateFlow
            // write is throttled: fps is collected at the root of RemoteDesktopScreen, so publishing
            // per frame recomposed the whole screen 30-60 times a second for a text overlay (P0-16).
            if (now - lastFpsPublishMs >= FPS_PUBLISH_INTERVAL_MS) {
                lastFpsPublishMs = now
                _fps.value = (frameTimestampsMs.size - 1) / elapsedSec
            }
        }
    }

    /** Last time [_fps] was written. Reset to 0 on stream start so the first rate publishes at once. */
    @Volatile private var lastFpsPublishMs = 0L

    // --- Frame-arrival watchdog (RemEx-5t4) ---
    // A display/target switch — or a host slow to tear down the previous DXGI capture — can leave the
    // stream silently black: StartDesktopStream returns, but no frames arrive AND no desktopError is
    // emitted, so neither the error path nor reconnect ever fires (the unplugged-monitor case self-
    // heals because the host emits an error; the host-slow case does not). The watchdog arms on stream
    // start, is reset by every decoded frame, and triggers a reconnect if no frame arrives within the
    // stall timeout. It also backstops the H.264 decoder-init silent-death path (RemEx-x0b).
    @Volatile private var lastFrameArrivalMs = 0L
    private var frameWatchdogJob: Job? = null

    // Decode-progress escalation state (RemEx-vj7b). lastDecodeProgressMs advances when H.264
    // frames are actually rendered (sampled via renderedFrameCount) or an MJPEG bitmap decodes.
    // decodeStallRestarts deliberately survives stream starts — actuallyStartStreaming resets
    // reconnectAttempts, so that counter can't bound this — and resets on manual stop or progress.
    @Volatile private var lastDecodeProgressMs = 0L
    @Volatile private var decodeStallRestarts = 0

    // Connect-time failures — the PC never answered, or went quiet mid-handshake (RemEx-nl0z).
    // SURVIVES STREAM STARTS for the same reason decodeStallRestarts does, and it is not optional
    // here: actuallyStartStreaming sets reconnectAttempts = 0, so routing these through the ordinary
    // reconnect budget would make maxReconnectAttempts unreachable and pin the backoff at its first
    // step. Against a sleeping PC that is a 15-second connect plus a radio wake, once every sixteen
    // seconds, until the user notices — the most expensive possible response to the one failure that
    // retrying cannot fix. Reset when a frame actually arrives, and on manual stop.
    @Volatile private var connectFailures = 0

    private fun onFrameArrived() {
        lastFrameArrivalMs = System.currentTimeMillis()
        // A frame is proof the PC answered, so the connect-failure episode is over (RemEx-nl0z).
        connectFailures = 0
    }

    /**
     * Routes one frame's payload to the decoder matching [codec] ("H264" / "Mjpeg"). An H.264 frame
     * that arrives before its decoder surface exists (the brief codec-switch window) is dropped rather
     * than mis-fed to the JPEG path — subsequent frames decode once the surface is created. (RemEx-w5v)
     */
    private fun routeFrameByCodec(codec: String, bytes: ByteArray, offset: Int, length: Int) {
        if (codec == RemoteDesktopFrameEnvelope.CODEC_H264) {
            val decoder = activeH264Decoder
            if (decoder != null) {
                decoder.decodeFrame(bytes, offset, length)
                recordFrameTimestamp()
            }
        } else {
            decodeFrame(bytes, offset, length)
        }
    }

    private fun armFrameWatchdog() {
        frameWatchdogJob?.cancel()
        lastFrameArrivalMs = System.currentTimeMillis()
        lastDecodeProgressMs = lastFrameArrivalMs
        lastFpsPublishMs = 0L
        frameWatchdogJob =
                viewModelScope.launch {
                    var lastRenderedSample = -1
                    var keyframeNudgeSent = false
                    // delay() is cancellable, so cancelling the job (stop/clear) exits the loop.
                    while (true) {
                        delay(FRAME_WATCHDOG_POLL_MS)
                        if (!_isStreaming.value) continue
                        // A reconnect already in flight will re-arm the watchdog on the next start.
                        if (reconnectJob?.isActive == true) continue
                        val now = System.currentTimeMillis()

                        // H.264 decode progress = the decoder's rendered-frame counter advancing.
                        // (MJPEG progress is stamped directly by decodeFrame's success path.)
                        val rendered = activeH264Decoder?.renderedFrameCount ?: -1
                        if (rendered >= 0 && rendered != lastRenderedSample) {
                            lastRenderedSample = rendered
                            lastDecodeProgressMs = now
                            keyframeNudgeSent = false
                            decodeStallRestarts = 0
                        }

                        // Transport stall (RemEx-5t4): nothing arriving at all — reconnect.
                        val arrivalGap = now - lastFrameArrivalMs
                        if (arrivalGap >= FRAME_STALL_TIMEOUT_MS) {
                            Log.w(TAG, "No frame in ${arrivalGap}ms; stream appears stalled — reconnecting.")
                            attemptReconnect()
                            continue
                        }

                        // Frames ARRIVE but nothing decodes (RemEx-vj7b): the decoder missed (or never
                        // got) its SPS/PPS+IDR — the state the arrival reset above masks. Escalate:
                        // one keyframe nudge, then automate the manual monitor-switch fix (a full
                        // stop+restart), bounded by MAX_DECODE_STALL_RESTARTS.
                        val decodeGap = now - lastDecodeProgressMs
                        if (decodeGap >= DECODE_STALL_RESTART_MS) {
                            if (decodeStallRestarts < MAX_DECODE_STALL_RESTARTS) {
                                decodeStallRestarts++
                                Log.w(
                                        TAG,
                                        "Frames arriving but none decoded in ${decodeGap}ms; restarting " +
                                                "stream ($decodeStallRestarts/$MAX_DECODE_STALL_RESTARTS)."
                                )
                                // Re-baseline so this loop can't double-fire before the restart
                                // re-arms a fresh watchdog.
                                lastDecodeProgressMs = now
                                keyframeNudgeSent = false
                                restartStreamWithCurrentTarget()
                            }
                        } else if (decodeGap >= DECODE_STALL_KEYFRAME_MS && !keyframeNudgeSent) {
                            keyframeNudgeSent = true
                            Log.w(TAG, "Frames arriving but none decoded in ${decodeGap}ms; requesting keyframe.")
                            requestKeyframe()
                        }
                    }
                }
    }

    private fun cancelFrameWatchdog() {
        frameWatchdogJob?.cancel()
        frameWatchdogJob = null
    }

    // --- Background gating (perf audit P0-4) ---
    // Backgrounding the app used to leave the PC capturing, encoding and sending at full rate, and the
    // watchdog above firing keyframe nudges and restarts at a stream nobody could see. The screen now
    // reports its lifecycle here; see RemoteDesktopBackgroundGate for why this is a stop + restart and
    // why the watchdog is disarmed with it rather than left to read the pause as a stall.
    private val backgroundGate = RemoteDesktopBackgroundGate()

    /**
     * Called by the screen whenever its lifecycle crosses STARTED. Going to the background stops the
     * stream on the host and disarms the frame watchdog; coming back restarts it, which re-arms the
     * watchdog and makes the host's new encoder open with SPS/PPS+IDR, so the picture is current
     * rather than the frame from before the pause. A fresh stream that still fails to decode is
     * handled by the watchdog's own keyframe nudge — the existing throttled path — as on any start.
     */
    fun setAppForeground(foreground: Boolean) {
        val streamWanted = _isStreaming.value || reconnectJob?.isActive == true || pendingStreamStart
        when (backgroundGate.onForegroundChanged(foreground, streamWanted)) {
            RemoteDesktopBackgroundGate.Action.NONE -> Unit
            RemoteDesktopBackgroundGate.Action.PAUSE -> pauseStreamForBackground()
            RemoteDesktopBackgroundGate.Action.RESUME -> {
                Log.i(TAG, "Back in the foreground; restarting the desktop stream.")
                startStreaming()
            }
        }
    }

    private fun pauseStreamForBackground() {
        Log.i(TAG, "Backgrounded; stopping the desktop stream until the app returns.")
        // Same order as stopStreaming: a LOCKED modifier must not stay held on the PC for however
        // long the phone sits in a pocket (RemEx-yi8o).
        releaseAllModifiers()
        reconnectJob?.cancel()
        reconnectJob = null
        restartJob?.cancel()
        restartJob = null
        // Disarm BEFORE the stream stops: a running watchdog would read the silence as a stall and
        // reconnect in the background (REGRESSION-GUARDS "Frame-arrival watchdog").
        cancelFrameWatchdog()
        catalogTimeoutJob?.cancel()
        catalogTimeoutJob = null
        pendingStreamStart = false
        // Deliberately NOT stopStreaming(): that ends the episode (resets decodeStallRestarts and
        // connectFailures, drops the display catalog, recycles the frame). This is a pause. The
        // current bitmap is kept because the UI stops collecting while stopped and may still hold it.
        _isStreaming.value = false
        // The host force-sends the current shape when the stream comes back (P0-20).
        cursorShapeCache.clear()
        // StopDesktopStream disconnects too, so no side-request socket is left open (P0-7).
        forgetDesktopSideSocket()
        if (RemexCoreClient.isLibraryLoaded) {
            RemexCoreClient.StopDesktopStream().getOrNull()
        }
    }

    // --- Idle desktop socket (perf audit P0-7) ---
    // The display-catalog preload, and a window query or action, open /ws/desktop with no stream on
    // it, and nothing used to close it again. See DesktopSocketIdlePolicy for when closing is safe.
    // Main thread only, like the stream flags the policy reads - that is what orders the close ahead
    // of any DesktopStart on the core's desktop work queue.
    private var desktopSideSocketMayBeOpen = false
    private var desktopSocketIdleJob: Job? = null

    /** A side request is using (or has just reopened) the desktop socket; restart its idle clock. */
    private fun armDesktopSocketIdleClose() {
        desktopSideSocketMayBeOpen = true
        desktopSocketIdleJob?.cancel()
        desktopSocketIdleJob =
                viewModelScope.launch {
                    delay(DesktopSocketIdlePolicy.IDLE_CLOSE_MS)
                    closeIdleDesktopSocket("idle")
                }
    }

    /** The stream now owns the socket, or a stop has already disconnected it. */
    private fun forgetDesktopSideSocket() {
        desktopSideSocketMayBeOpen = false
        desktopSocketIdleJob?.cancel()
        desktopSocketIdleJob = null
    }

    private fun closeIdleDesktopSocket(why: String) {
        val startScheduled = reconnectJob?.isActive == true || restartJob?.isActive == true
        if (!DesktopSocketIdlePolicy.mayClose(
                        socketMayBeOpen = desktopSideSocketMayBeOpen,
                        isStreaming = _isStreaming.value,
                        pendingStreamStart = pendingStreamStart,
                        startScheduled = startScheduled,
                )
        ) {
            return
        }
        forgetDesktopSideSocket()
        // A catalog query whose reply has not come must be asked again next time rather than
        // assumed in flight; the disconnect may have eaten its answer. A reply that does still
        // arrive (the query reopened the socket after this close) re-arms this close.
        if (!displaysLoaded) catalogRequested = false
        Log.i(TAG, "Closing the stream-less desktop socket ($why).")
        if (RemexCoreClient.isLibraryLoaded) {
            RemexCoreClient.StopDesktopStream().getOrNull()
        }
    }

    /**
     * Whether a tagged desktop error describes a failure to REACH the PC rather than something going
     * wrong on a PC that answered (RemEx-nl0z).
     *
     * Matched on the code, not the message, for the same reason the messages are localized at all:
     * the text is composed in Remex.Core and varies by locale, so any comparison against it would be
     * a check that silently passes in English and fails everywhere else. An untagged or unknown error
     * is treated as NOT a connect failure — the conservative answer, since it keeps the pre-existing
     * retry behaviour for everything this function does not recognise.
     */
    private fun isConnectFailure(raw: String?): Boolean {
        val code = raw.orEmpty().substringBefore('\u001F', missingDelimiterValue = "")
        return code == DesktopErrorCodes.CONNECT_TIMEOUT || code == DesktopErrorCodes.HANDSHAKE_TIMEOUT
    }

    /**
     * Maps a host desktop-error string to a localized message. The host may tag errors as
     * "code\u001Farg\u001FenglishFallback" (see Remex.Core DesktopErrorCodes); untagged/legacy errors
     * and unknown codes fall back to the host's plain English text. (RemEx-728)
     */
    private fun localizeDesktopError(raw: String?): String? {
        if (raw.isNullOrEmpty()) return raw
        val parts = raw.split('\u001F')
        if (parts.size < 3) return raw // untagged legacy text — show as-is
        val code = parts[0]
        val arg = parts[1]
        val fallback = parts.subList(2, parts.size).joinToString("\u001F")
        val app = getApplication<Application>()
        return when (code) {
            DesktopErrorCodes.CAPTURE_UNAVAILABLE -> app.getString(R.string.rd_err_capture_unavailable)
            DesktopErrorCodes.CAPTURE_STOPPED ->
                    arg.toIntOrNull()?.let { app.getString(R.string.rd_err_capture_stopped, it) }
                            ?: fallback
            DesktopErrorCodes.TARGET_UNAVAILABLE -> app.getString(R.string.rd_err_target_unavailable)
            DesktopErrorCodes.TARGET_SWITCH_UNSUPPORTED ->
                    app.getString(R.string.rd_err_target_switch_unsupported)
            DesktopErrorCodes.RUNTIME_UNAVAILABLE -> app.getString(R.string.rd_err_runtime_unavailable)
            DesktopErrorCodes.INPUT_UNAVAILABLE -> app.getString(R.string.rd_err_input_unavailable)
            DesktopErrorCodes.STOPPED_BY_HOST -> app.getString(R.string.rd_err_stopped_by_host)
            // Raised client-side rather than by the host (RemEx-nl0z). Both take host:port as the
            // arg, and both are kept distinct because the next step differs: a connect timeout means
            // the PC was never reached, while a handshake timeout means it WAS reached and the
            // certificate matched, so telling the user to check the network would send them the
            // wrong way.
            DesktopErrorCodes.CONNECT_TIMEOUT ->
                    if (arg.isNotEmpty()) app.getString(R.string.rd_err_connect_timeout, arg)
                    else fallback.ifEmpty { raw }
            DesktopErrorCodes.HANDSHAKE_TIMEOUT ->
                    if (arg.isNotEmpty()) app.getString(R.string.rd_err_handshake_timeout, arg)
                    else fallback.ifEmpty { raw }
            else -> fallback.ifEmpty { raw }
        }
    }

    private val _configState = MutableStateFlow(RemoteDesktopConfigState())
    val configState: StateFlow<RemoteDesktopConfigState> = _configState.asStateFlow()

    private val _activeCodecState = MutableStateFlow("Mjpeg")
    val activeCodecState: StateFlow<String> = _activeCodecState.asStateFlow()

    // Available remote-display targets (populated from the host display catalog) and the
    // currently selected target token. Empty until the first catalog arrives.
    private val _displayTargets = MutableStateFlow<List<DisplayTargetOption>>(emptyList())
    val displayTargets: StateFlow<List<DisplayTargetOption>> = _displayTargets.asStateFlow()

    private val _selectedDisplayToken = MutableStateFlow("")
    val selectedDisplayToken: StateFlow<String> = _selectedDisplayToken.asStateFlow()

    /** True once a display catalog has been received this connection. */
    private var displaysLoaded = false
    /** Guards against firing duplicate catalog queries while one is in flight. */
    private var catalogRequested = false
    /** Desired target token loaded from persisted prefs; resolved against the catalog on arrival. */
    /**
     * The remembered display choice AS STORED, which is not a [DisplayTargetOption.token].
     * See [rememberedTargetFor] for the format and why they differ (RemEx-ynur).
     */
    private var desiredDisplayTarget: String = ""
    /** Set when startStreaming() is waiting for the catalog before it can begin. */
    private var pendingStreamStart = false
    private var catalogTimeoutJob: Job? = null

    private val _streamPixelWidth = MutableStateFlow(1920)
    val streamPixelWidth: StateFlow<Int> = _streamPixelWidth.asStateFlow()

    private val _streamPixelHeight = MutableStateFlow(1080)
    val streamPixelHeight: StateFlow<Int> = _streamPixelHeight.asStateFlow()

    // False until the host delivers real desktop metadata (screen dimensions) for the CURRENT
    // stream. The initial fit/zoom must wait for this so it never computes the framing against the
    // 1920x1080 placeholders above — those exist only to give the H.264 decoder a valid surface
    // before metadata arrives. Reset on every fresh stream start, set true on first real meta. (RemEx-4k4)
    private val _desktopMetaReady = MutableStateFlow(false)
    val desktopMetaReady: StateFlow<Boolean> = _desktopMetaReady.asStateFlow()

    val savedDesktopDefaults =
            settingsManager.remoteDesktopPreferencesFlow.stateIn(
                    viewModelScope,
                    SharingStarted.WhileSubscribed(5000),
                    SettingsManager.RemoteDesktopPreferences()
            )

    val directTouch: StateFlow<Boolean> =
            settingsManager
                    .remoteDesktopPreferencesFlow
                    .map { it.directTouch }
                    .stateIn(viewModelScope, SharingStarted.WhileSubscribed(5000), false)

    val pointerSpeed: StateFlow<Float> =
            settingsManager
                    .remoteDesktopPreferencesFlow
                    .map { it.pointerSpeed }
                    .stateIn(viewModelScope, SharingStarted.WhileSubscribed(5000), 1.0f)

    val verticalScrollSensitivity: StateFlow<Float> =
            settingsManager
                    .remoteDesktopPreferencesFlow
                    .map { it.verticalScrollSensitivity }
                    .stateIn(viewModelScope, SharingStarted.WhileSubscribed(5000), 1.0f)

    val horizontalScrollSensitivity: StateFlow<Float> =
            settingsManager
                    .remoteDesktopPreferencesFlow
                    .map { it.horizontalScrollSensitivity }
                    .stateIn(viewModelScope, SharingStarted.WhileSubscribed(5000), 1.0f)

    val cursorScale: StateFlow<Float> =
            settingsManager
                    .remoteDesktopPreferencesFlow
                    .map { it.cursorScale }
                    .stateIn(viewModelScope, SharingStarted.WhileSubscribed(5000), 1.0f)

    /** Tracks reconnection attempts to avoid stacking. */
    private var reconnectJob: Job? = null
    private var reconnectAttempts = 0
    private val maxReconnectAttempts = 5

    // Lower than maxReconnectAttempts on purpose (RemEx-nl0z): each of these costs a full 15-second
    // connect timeout against a PC that is not answering, so three is already about 50 seconds of
    // trying before the phone stops and explains itself.
    private val maxConnectFailures = 3

    var activeH264Decoder: H264StreamDecoder? = null

    /**
     * Clears the active H.264 decoder reference ONLY if it still points at [decoder].
     * Called when a TextureView surface is destroyed. During a key()-driven AndroidView
     * rebuild (stream resolution change), the old surface's destroy callback can fire after
     * the new surface has already published its decoder; an unconditional null-out would
     * clobber the live decoder and starve the stream. The identity guard prevents that.
     */
    fun onH264DecoderReleased(decoder: H264StreamDecoder) {
        if (activeH264Decoder === decoder) {
            activeH264Decoder = null
        }
    }

    /**
     * Called when an [H264StreamDecoder] fails to initialize its hardware MediaCodec. The decoder has
     * already released itself, so the stream would otherwise hang on a black screen with no recovery.
     * Mark streaming stopped and trigger a backoff reconnect (which, after maxReconnectAttempts,
     * surfaces a clear localized "connection lost" error). (RemEx-x0b)
     */
    fun onH264DecoderInitFailed() {
        Log.e(TAG, "H.264 decoder failed to initialize; triggering reconnect.")
        activeH264Decoder = null
        _isStreaming.value = false
        attemptReconnect()
    }

    init {
        // A running stream holds the background connection so the idle teardown never stops the
        // keepalive under it (RemEx-9yei0). Observes the flag only; the stream itself is untouched.
        viewModelScope.launch {
            _isStreaming.collect { streaming ->
                if (streaming) ConnectionActivity.hold(ConnectionActivity.REMOTE_DESKTOP)
                else ConnectionActivity.release(ConnectionActivity.REMOTE_DESKTOP)
            }
        }
        viewModelScope.launch {
            settingsManager.remoteDesktopPreferencesFlow.collect { prefs ->
                _configState.value = StreamSettingsRules.fromPreferences(prefs)
                desiredDisplayTarget = prefs.displayTarget
            }
        }

        viewModelScope.launch(Dispatchers.Default) {
            RemexClientManager.frames.collect { bytes ->
                // Prefer the per-frame codec tag from the host's frame envelope, so a frame is always
                // decoded by the codec that actually produced it — even mid codec-switch, before the
                // metadata flip arrives. Legacy hosts send raw, untagged bytes (tryRead == null);
                // route those by the negotiated codec as before. (RemEx-w5v)
                val env = RemoteDesktopFrameEnvelope.tryRead(bytes)
                if (env != null) {
                    routeFrameByCodec(env.codec, env.bytes, env.payloadOffset, env.payloadLength)
                } else {
                    // Legacy host: the whole frame IS the payload.
                    routeFrameByCodec(_activeCodecState.value, bytes, 0, bytes.size)
                }
                // Reset the stall watchdog on every arriving frame, regardless of codec. (RemEx-5t4)
                onFrameArrived()
            }
        }

        viewModelScope.launch {
            RemexClientManager.hostCapabilities.collect { hostInfo ->
                try {
                    _capabilityState.value = parseHostCapabilities(hostInfo)
                } catch (e: Exception) {
                    Log.w(TAG, "Failed to parse host capabilities", e)
                    _capabilityState.value =
                            RemoteDesktopCapabilityState(
                                    supportsRemoteDesktop = false,
                                    supportsCursorQuery = false,
                                    supportsAdvancedWindowControl = false,
                                    // False here rather than the field's usual "assume yes" default:
                                    // an unparseable payload also sets supportsRemoteDesktop false,
                                    // so there is no session to input into and nothing is lost by
                                    // agreeing.
                                    supportsInputSimulation = false,
                                    unavailableReason = getApplication<Application>().getString(R.string.status_metadata_unavailable)
                            )
                }
            }
        }

        viewModelScope.launch {
            RemexClientManager.desktopDisplayCatalog.collect { catalogJson ->
                handleDisplayCatalog(catalogJson)
            }
        }

        viewModelScope.launch {
            RemexClientManager.desktopCursorShape.collect { shapeJson ->
                handleCursorShape(shapeJson)
            }
        }

        viewModelScope.launch {
            RemexClientManager.desktopCursorState.collect { stateJson ->
                handleCursorState(stateJson)
            }
        }

        viewModelScope.launch {
            RemexClientManager.desktopCursorBinary.collect { packet ->
                handleCursorBinary(packet)
            }
        }

        viewModelScope.launch {
            RemexClientManager.desktopErrors.collect { errorText ->
                // **ADVISORY, NOT FATAL — TAKE IT OFF THIS PATH BEFORE ANYTHING ELSE (RemEx-iaxc).**
                // The PC is telling us it cannot inject our input (a declined Wayland portal prompt,
                // with no xdotool or ydotool to fall back to) while the video stream is entirely
                // healthy. Everything below clears _isStreaming and reconnects, which here would blank
                // a working picture and then re-trigger the very dialog the user just declined - on a
                // loop, once per input event. Say so over the video and carry on streaming.
                if (isInputUnavailableError(errorText)) {
                    Log.w(TAG, "Host is discarding our input: $errorText")
                    _inputUnavailable.value = localizeDesktopError(errorText)
                    return@collect
                }

                // The PC user pressed Stop (RemEx-vvzv5). Retrying would undo that, so end exactly as
                // a manual stop does: no reconnect, and the native stop flag keeps input from quietly
                // reopening the stream. The message is set AFTER stopStreaming so the stop cannot clear
                // it; the next manual start clears it and resets the reconnect budget as usual.
                if (isStoppedByHostError(errorText)) {
                    Log.i(TAG, "The PC stopped the screen view.")
                    stopStreaming()
                    _desktopError.value = localizeDesktopError(errorText)
                    return@collect
                }

                Log.e(TAG, "Desktop stream error: $errorText")
                _desktopError.value = localizeDesktopError(errorText)
                _isStreaming.value = false

                // Connect-time failures are budgeted separately from stream errors (RemEx-nl0z).
                // A stream error means the PC was there and something went wrong, so retrying is
                // usually right; these mean the PC never answered at all, where each retry costs a
                // 15-second connect and buys nothing. Their counter survives the stream start that
                // resets reconnectAttempts, so this budget is the one that actually bounds them.
                if (isConnectFailure(errorText)) {
                    connectFailures++
                    if (connectFailures >= maxConnectFailures) {
                        Log.w(TAG, "Giving up after $connectFailures connect failures")
                        // Nothing will restart the stream now, so the 1 Hz watchdog poll has nothing
                        // left to watch. It is already inert (it gates on _isStreaming, cleared just
                        // above), but leaving a timer running on the screen the user is now sitting
                        // on reading an error is waste with no upside.
                        cancelFrameWatchdog()
                        // Deliberately no attemptReconnect: leave the explanation on screen. It is
                        // the whole point of RemEx-nl0z that this case says something rather than
                        // stalling silently, and a retry would clear it a second later.
                        return@collect
                    }
                }

                attemptReconnect()
            }
        }

        viewModelScope.launch {
            RemexClientManager.desktopMeta.collect { metaData ->
                try {
                    val json = JSONObject(metaData)
                    hostScreenWidth = json.optInt("screenWidth", 1920)
                    hostScreenHeight = json.optInt("screenHeight", 1080)
                    hostDesktopLeft = json.optInt("desktopLeft", 0)
                    hostDesktopTop = json.optInt("desktopTop", 0)
                    // Real dimensions are now in hand for this stream — unblock the initial fit so it
                    // frames against the true monitor size instead of the 1920x1080 placeholder. (RemEx-4k4)
                    _desktopMetaReady.value = true
                    // Parse cursor position from host (for trackpad mode). When the host marks the
                    // cursor as outside the captured surface (e.g. on another monitor in single-
                    // display capture), hide the overlay via the hostCursorVisible flag. We keep the
                    // last raw coordinates (which may be negative on monitors left of/above primary)
                    // rather than overwriting them with a sentinel. Legacy hosts omit cursorVisible
                    // -> treated as visible.
                    if (json.has("cursorX") && json.has("cursorY")) {
                        val cursorVisible = json.optBoolean("cursorVisible", true)
                        _hostCursorVisible.value = cursorVisible
                        if (cursorVisible) {
                            _hostCursorX.value = json.optDouble("cursorX", 0.0).toFloat()
                            _hostCursorY.value = json.optDouble("cursorY", 0.0).toFloat()
                        }
                        _hostCursor.value = HostCursorSample(
                                _hostCursorX.value, _hostCursorY.value, cursorVisible)
                    }
                    // Only update the codec when codecInfo is actually present. Live cursor-position
                    // updates arrive as lightweight DesktopMeta messages with no codecInfo, and must
                    // NOT reset the codec to Mjpeg — that would break an active H.264 stream.
                    val codecInfo = json.optJSONObject("codecInfo")
                    if (codecInfo != null) {
                        _activeCodecState.value = codecInfo.optString("codec", "Mjpeg")
                    }
                    // Parse encoded stream pixel dimensions for H.264 decoder initialization. Prefer
                    // encodedWidth/Height — the true post-scale encoder output size — over pixelWidth/
                    // Height (the unscaled screen size on hosts predating the encoded-dims fields).
                    // Like codecInfo above, lightweight cursor-position DesktopMeta updates carry no
                    // resolution — the host serializes these as 0 on those — and must NOT clobber the
                    // active stream resolution. streamPixelWidth/Height key the H264 decoder's
                    // AndroidView; a 0x0 value rebuilds it with an invalid surface, which fails to
                    // decode and triggers a teardown/reconnect loop (the landscape<->portrait flip).
                    // Only adopt a positive, real resolution.
                    val encodedWidth = json.optInt("encodedWidth", 0)
                    val encodedHeight = json.optInt("encodedHeight", 0)
                    val pixelWidth = if (encodedWidth > 0) encodedWidth else json.optInt("pixelWidth", 0)
                    val pixelHeight = if (encodedHeight > 0) encodedHeight else json.optInt("pixelHeight", 0)
                    if (pixelWidth > 0 && pixelHeight > 0) {
                        _streamPixelWidth.value = pixelWidth
                        _streamPixelHeight.value = pixelHeight
                    }
                    Log.i(TAG, "Desktop stream metadata parsed: activeCodec=${_activeCodecState.value}, host encoded=${encodedWidth}x$encodedHeight pixel=${pixelWidth}x$pixelHeight, adopted streamRes=${_streamPixelWidth.value}x${_streamPixelHeight.value}")
                } catch (e: Exception) {
                    Log.w(TAG, "Failed to parse desktop meta", e)
                }
            }
        }

        viewModelScope.launch {
            RemexClientManager.desktopWindowResults.collect { resultJson ->
                try {
                    val json = JSONObject(resultJson)
                    val success = json.optBoolean("success", false)
                    if (!success) {
                        _windowActionError.value =
                                json.optString("errorText").takeIf { it.isNotBlank() }
                                        ?: getApplication<Application>().getString(R.string.remote_desktop_action_failed)
                        return@collect
                    }

                    _windowActionError.value = null
                    val windowsArray = json.optJSONArray("windows")
                    if (windowsArray != null) {
                        val windows = buildList {
                            for (index in 0 until windowsArray.length()) {
                                val item = windowsArray.optJSONObject(index) ?: continue
                                add(
                                        DesktopWindowModel(
                                                id = item.optString("id"),
                                                title =
                                                        item.optString("title").ifBlank {
                                                            getApplication<Application>().getString(R.string.remote_desktop_untitled_window)
                                                        },
                                                className =
                                                        item.optString("className").takeIf {
                                                            it.isNotBlank()
                                                        },
                                                desktopNumber =
                                                        item.optInt("desktopNumber").takeIf {
                                                            item.has("desktopNumber")
                                                        },
                                                isActive = item.optBoolean("isActive", false)
                                        )
                                )
                            }
                        }
                        _windowResults.value = windows
                    }
                } catch (e: Exception) {
                    Log.w(TAG, "Failed to parse desktop window result", e)
                    _windowActionError.value = getApplication<Application>().getString(R.string.remote_desktop_metadata_unavailable)
                }
            }
        }

        viewModelScope.launch {
            RemexClientManager.isConnected.collect { connected ->
                if (!connected) {
                    // The socket is already down, so keyUp sends below are best-effort, but the
                    // local latch state MUST reset — otherwise a chip could read LOCKED against a
                    // host that no longer has any idea a key is held (RemEx-yi8o).
                    releaseAllModifiers()
                    _isStreaming.value = false
                    recycleCurrentFrame()
                    cursorShapeCache.clear() // P0-20
                    // Force a fresh catalog query on the next connection.
                    catalogRequested = false
                    displaysLoaded = false
                    attemptReconnect()
                } else {
                    // Connection restored — reset reconnect counter
                    reconnectAttempts = 0
                    reconnectJob?.cancel()
                    reconnectJob = null
                    // Pre-load the display catalog so the picker is available in settings
                    // before the user starts a stream.
                    ensureDisplayCatalogLoaded()
                }
            }
        }

        // Perf audit P0-7: a stream-less desktop socket closes on ON_STOP rather than waiting out its
        // idle window. The APP-level flag (P0-5), not the screen's setAppForeground: the preload runs
        // on connect, so the socket can be open while this screen is not even showing. A running
        // stream is left to the P0-4 pause, which the policy enforces by refusing while one exists.
        viewModelScope.launch {
            RemexClientManager.appForeground.collect { foreground ->
                if (!foreground) closeIdleDesktopSocket("app backgrounded")
            }
        }
    }

    /**
     * Decodes a JPEG frame using bitmap pooling to avoid OOM. Uses inBitmap for memory reuse when
     * dimensions match.
     */
    private fun decodeFrame(bytes: ByteArray, offset: Int, length: Int) {
        if (length <= 0) {
            Log.w(TAG, "decodeFrame: Received empty payload")
            return
        }
        // Bounds are guaranteed by the envelope parser today, but check anyway: a bad range makes
        // BitmapFactory throw ArrayIndexOutOfBoundsException, which is NOT an IllegalArgumentException
        // and so would escape the catch below, cancel the frames collector, and stop video with no
        // error shown. Dropping one frame is the recoverable failure; losing the collector is not.
        if (offset < 0 || offset + length > bytes.size) {
            Log.w(TAG, "decodeFrame: range $offset+$length outside ${bytes.size}-byte buffer; dropping")
            return
        }

        try {
            // Try to reuse the previous bitmap buffer
            val existing = reusableBitmap
            if (existing != null && !existing.isRecycled) {
                decodeOptions.inBitmap = existing
            } else {
                decodeOptions.inBitmap = null
            }

            val decoded = BitmapFactory.decodeByteArray(bytes, offset, length, decodeOptions)
            if (decoded != null) {
                if (System.currentTimeMillis() % 1000 < 50) {
                    Log.d(
                            TAG,
                            "decodeFrame: Decoded frame, size: $length bytes, reused: ${decodeOptions.inBitmap != null}"
                    )
                }
                reusableBitmap = decoded
                publishDecodedFrame(decoded)
                lastDecodeProgressMs = System.currentTimeMillis()
            } else {
                Log.e(TAG, "decodeFrame: BitmapFactory returned null for $length bytes")
                // Fallback: Reset reuse if decoding failed
                decodeOptions.inBitmap = null
            }
        } catch (e: IllegalArgumentException) {
            // inBitmap reuse failed (dimensions changed) — decode without reuse
            decodeOptions.inBitmap = null
            try {
                val decoded = BitmapFactory.decodeByteArray(bytes, offset, length, decodeOptions)
                if (decoded != null) {
                    // Deliberately NOT recycled here. The draw lambda may still hold the old bitmap,
                    // and its isRecycled guard is evaluated during composition rather than at draw
                    // time, so recycling before the replacement reaches composition can throw
                    // "Cannot draw recycled bitmaps". Dropping the reference and letting the GC
                    // reclaim it is the policy recycleCurrentFrame() already documents for exactly
                    // this reason; this path had simply not followed it. The window is wider now that
                    // repaints come from an independent draw-phase tick (RemEx-9esj).
                    reusableBitmap = decoded
                    publishDecodedFrame(decoded)
                    lastDecodeProgressMs = System.currentTimeMillis()
                }
            } catch (e2: Exception) {
                Log.e(TAG, "Frame decode failed after fallback", e2)
            }
        } catch (e: OutOfMemoryError) {
            Log.e(TAG, "OOM during frame decode — recycling buffers", e)
            recycleCurrentFrame()
            System.gc()
        } catch (e: Exception) {
            Log.w(TAG, "Frame decode failed", e)
        }
    }

    private fun recycleCurrentFrame() {
        _currentBitmap.value = null
        // Don't recycle the bitmap eagerly — Compose may still be rendering the
        // previous frame.  Clearing the StateFlow reference lets the GC collect it
        // once the recomposition is done.
        reusableBitmap = null
    }

    /**
     * Attempts to restart the stream after transient network errors with exponential backoff (1s,
     * 2s, 4s, 8s, 16s).
     */
    private fun attemptReconnect() {
        if (!_capabilityState.value.supportsRemoteDesktop) return
        // Backgrounded: the stream was stopped on purpose, and the foreground restart owns bringing
        // it back. A stream error or socket drop arriving meanwhile must not restart it (P0-4).
        if (!backgroundGate.allowsStreamStart()) return
        if (reconnectJob?.isActive == true) return
        if (reconnectAttempts >= maxReconnectAttempts) {
            _desktopError.value = getApplication<Application>().getString(R.string.remote_desktop_connection_lost)
            return
        }

        reconnectJob =
                viewModelScope.launch {
                    val backoffMs = (1000L shl reconnectAttempts).coerceAtMost(16_000L)
                    reconnectAttempts++
                    Log.i(TAG, "Reconnect attempt $reconnectAttempts in ${backoffMs}ms")
                    delay(backoffMs)

                    if (RemexClientManager.isConnected.value &&
                                    _capabilityState.value.supportsRemoteDesktop
                    ) {
                        startStreaming()
                    }
                }
    }

    /**
     * Every `desktop_config` makes the host rebuild its encoder, and the sliders below fire on every
     * drag tick. This sends the first change at once and then only the settled value once ticks stop
     * for 200ms, instead of one rebuild per tick (perf P1-2). See [DesktopConfigPushDebouncer].
     */
    private val configPushDebouncer =
            DesktopConfigPushDebouncer(
                    scope = viewModelScope,
                    nowMs = { android.os.SystemClock.elapsedRealtime() },
                    send = { pushConfigIfStreaming() }
            )

    fun updateQuality(value: Int) {
        _configState.update { StreamSettingsRules.withQuality(it, value) }
        persistDesktopDefaults()
        configPushDebouncer.onChange()
    }

    fun updateTargetFps(value: Int) {
        _configState.update { StreamSettingsRules.withTargetFps(it, value) }
        persistDesktopDefaults()
        configPushDebouncer.onChange()
    }

    fun updateScale(value: Float) {
        _configState.update { StreamSettingsRules.withScale(it, value) }
        persistDesktopDefaults()
        configPushDebouncer.onChange()
    }

    /**
     * Applies a named preset in one shot — sets quality, target FPS, capture scale, and the preset
     * id together (persist + push once) instead of three separate slider writes. The capture SCALE
     * is the real FPS lever: the host's rawvideo->ffmpeg encode time scales with pixel count, so a
     * lower scale is what unlocks 120fps on a full-res monitor while the phone downscales for
     * display anyway. (RemEx-4k4 fps, RemEx-vj31 named presets)
     */
    fun applyDesktopPreset(preset: DesktopPreset, quality: Int, fps: Int, scale: Float) {
        _configState.update { StreamSettingsRules.withPreset(it, preset, quality, fps, scale) }
        persistDesktopDefaults()
        // Through the debouncer too: a tap is normally sent at once (leading edge), and routing it
        // here supersedes any trailing slider send still pending, so the host rebuilds once, not twice.
        configPushDebouncer.onChange()
    }

    /**
     * Switches to Custom without touching the current quality/fps/scale — it just stops treating
     * them as a named bundle so the raw sliders in the settings sheet become editable. (RemEx-vj31)
     */
    fun selectCustomPreset() {
        _configState.update { StreamSettingsRules.asCustom(it) }
        persistDesktopDefaults()
    }

    /** Whether the one-time Unlimited overflow warning has already been shown (RemEx-vj31). */
    val hasShownUnlimitedWarning: StateFlow<Boolean> =
            settingsManager.unlimitedWarningShownFlow.stateIn(
                    viewModelScope,
                    SharingStarted.WhileSubscribed(5000),
                    false
            )

    fun markUnlimitedWarningShown() {
        viewModelScope.launch { settingsManager.markUnlimitedWarningShown() }
    }

    /** How long the screenshot outcome stays on screen before clearing itself. */
    private val screenshotStatusVisibleMs = 5_000L

    private var screenshotStatusJob: Job? = null

    /**
     * Asks the PC to capture its screen (RemEx-byij).
     *
     * **REPORTS THE CAPTURE, NOT THE DELIVERY.** Since RemEx-66rf the host's real `command_response`
     * reaches this side, so `success` genuinely means the PC captured the screen and wrote the PNG —
     * a dead socket, an unknown verb and a failed capture now all come back false. (Before that they
     * read as success, and the first version of this method believed them.)
     *
     * What it still cannot promise is that the file ARRIVED. The host answers as soon as the PNG is
     * written and then OFFERS it to this phone separately, which the user accepts or declines
     * (RemEx-y7my). So the wording stops at "taken on the PC" and points at the notifications rather
     * than claiming a file the user may yet refuse is already here.
     *
     * No `DisplayLabel` parameter, though the host accepts one: it only shapes the FILE NAME and does
     * not choose which monitor is captured, and the label this screen holds for the selected display
     * is an already-localized string ("Primary display") that the host would sanitise to ASCII —
     * leaving nothing at all for a locale that does not use Latin script.
     */
    fun takeScreenshot() {
        // Cancel rather than queue: a second tap replaces the first message instead of waiting five
        // seconds behind it, and the timer restarts so the newest outcome gets its full time.
        screenshotStatusJob?.cancel()
        // No dispatcher: SendCommand switches to a background thread itself (RemEx-66rf), so naming
        // one here would decide nothing. It waits for the PC's answer, which is why it must not be
        // called from a thread that cannot afford to wait — and why it no longer lets anyone do that.
        screenshotStatusJob =
                viewModelScope.launch {
                    val request =
                            JSONObject().apply {
                                put("action", "SCREENSHOT")
                                put("parameters", JSONObject())
                            }

                    // Two distinct failures collapse into one message on purpose. runCatching covers
                    // the native library being missing; `success: false` covers everything the PC
                    // reports - not connected, timed out, capture refused. The host's own text is
                    // deliberately not shown: it is developer English it never translates.
                    val captured =
                            runCatching {
                                        JSONObject(
                                                        RemexCoreClient.SendCommand(
                                                                        request.toString()
                                                                )
                                                                .getOrThrow()
                                                )
                                                .optBoolean("success", false)
                                    }
                                    .onFailure { Log.w(TAG, "Screenshot command failed", it) }
                                    .getOrDefault(false)

                    _screenshotStatus.value =
                            getApplication<Application>()
                                    .getString(
                                            if (captured) R.string.screenshot_taken
                                            else R.string.screenshot_failed
                                    )
                    delay(screenshotStatusVisibleMs)
                    _screenshotStatus.value = null
                }
    }

    /**
     * Adaptive-scale switch (live-check D3). A tap is one change, so the debouncer's leading edge
     * sends it at once; it also supersedes any slider send still pending (one host rebuild).
     */
    fun updateAdaptiveScale(enabled: Boolean) {
        _configState.update { it.copy(adaptiveScale = enabled) }
        viewModelScope.launch { settingsManager.saveRemoteDesktopAdaptiveScale(enabled) }
        configPushDebouncer.onChange()
    }

    fun updateDirectTouch(enabled: Boolean) {
        viewModelScope.launch { settingsManager.saveRemoteDesktopDirectTouch(enabled) }
    }

    fun updatePointerSpeed(speed: Float) {
        viewModelScope.launch {
            settingsManager.saveRemoteDesktopPointerSpeed(speed.coerceIn(0.25f, 3.0f))
        }
    }

    fun updateCursorScale(value: Float) {
        viewModelScope.launch {
            settingsManager.saveRemoteDesktopCursorScale(value.coerceIn(0.5f, 2.5f))
        }
    }

    fun updateScrollSensitivity(vertical: Float, horizontal: Float) {
        viewModelScope.launch {
            settingsManager.saveRemoteDesktopScrollSensitivity(
                    vertical.coerceIn(0.1f, 5.0f),
                    horizontal.coerceIn(0.1f, 5.0f)
            )
        }
    }

    fun startStreaming() {
        if (!RemexCoreClient.isLibraryLoaded) {
            _desktopError.value = getApplication<Application>().getString(R.string.status_native_lib_not_loaded)
            return
        }

        if (!_capabilityState.value.supportsRemoteDesktop) {
            _desktopError.value =
                    _capabilityState.value.unavailableReason
                            ?: getApplication<Application>().getString(R.string.remote_desktop_unavailable_fallback)
            return
        }

        // Display selection requires the host's display catalog before we can name a target.
        // Query it first; once it arrives (handleDisplayCatalog) the stream starts with the
        // chosen target. If the catalog never arrives, fall back to a legacy (host-default) start.
        if (!displaysLoaded) {
            clearErrorIfFreshAttempt()
            pendingStreamStart = true
            requestDisplayCatalog()
            scheduleCatalogTimeoutFallback()
            return
        }

        actuallyStartStreaming()
    }

    /**
     * Clears the on-screen error, but ONLY when this start is not itself the consequence of one.
     *
     * A retry driven by a connect failure must not erase the explanation that triggered it, or the
     * user gets a one-second flash of the message every sixteen seconds and a stalled screen in
     * between — barely better than the silence RemEx-nl0z existed to fix.
     *
     * ONE FUNCTION BECAUSE THERE ARE TWO EXITS, and guarding only the obvious one is the bug this
     * replaced. startStreaming returns early when the display catalog has not loaded, and that is
     * durably reachable rather than transient — an empty catalog, a catalog that fails to parse, or
     * a host whose control socket is up but never answers the display query all leave displaysLoaded
     * false indefinitely. On exactly those hosts the unguarded clear reproduced the flashing message
     * this exists to prevent.
     */
    private fun clearErrorIfFreshAttempt() {
        if (connectFailures == 0) {
            _desktopError.value = null
        }
    }

    private fun actuallyStartStreaming() {
        // Every start funnels through here (reconnect backoff, catalog arrival or timeout, display
        // switch restart), so this one check keeps a backgrounded stream stopped whatever raced the
        // pause. The foreground restart comes back through startStreaming (P0-4).
        if (!backgroundGate.allowsStreamStart()) {
            Log.i(TAG, "Stream start suppressed while backgrounded.")
            catalogTimeoutJob?.cancel()
            catalogTimeoutJob = null
            pendingStreamStart = false
            return
        }

        // Cleared unconditionally, unlike the fatal error above (RemEx-iaxc). This is NOT because a
        // new session re-asks for permission on its own - it does not, which is exactly why
        // retryInputPermission() exists (RemEx-5bwpv): a refusal usually outlives the reconnect, and
        // Connor decided 2026-08-20 that re-arming the PC's prompt must stay user-initiated rather
        // than firing automatically here or from attemptReconnect. It is cleared because the new
        // session re-reports from scratch (the host's once-per-session guard is per connection), so
        // holding a stale banner would only race the fresh one, and on a PC where the user has since
        // fixed it by restarting RemEx the banner would be a lie that never cleared.
        _inputUnavailable.value = null

        catalogTimeoutJob?.cancel()
        catalogTimeoutJob = null
        pendingStreamStart = false
        // The stream owns the desktop socket from here; its own stop path disconnects it (P0-7).
        forgetDesktopSideSocket()

        val config = buildConfigJson()
        clearErrorIfFreshAttempt()
        // Wait for THIS stream's metadata before the initial fit fires (RemEx-4k4).
        _desktopMetaReady.value = false
        reconnectAttempts = 0
        RemexCoreClient.StartDesktopStream(config.toString()).getOrNull()
        _isStreaming.value = true
        // Arm the stall watchdog so a silently-black start (no frames, no error) self-recovers. (RemEx-5t4)
        armFrameWatchdog()
    }

    /**
     * Eagerly loads the display catalog (e.g. as soon as the device connects) so the display
     * picker is available in settings before the first stream. No-op if already loaded, a
     * request is in flight, or a stream start is already driving its own query.
     */
    fun ensureDisplayCatalogLoaded() {
        if (displaysLoaded || catalogRequested || pendingStreamStart) return
        if (!RemexCoreClient.isLibraryLoaded) return
        if (!_capabilityState.value.supportsRemoteDesktop) return
        requestDisplayCatalog()
    }

    /** Asks the host for its catalog of displays / capture modes over the desktop channel. */
    private fun requestDisplayCatalog() {
        if (!RemexCoreClient.isLibraryLoaded) return
        catalogRequested = true
        Log.i(TAG, "Requesting display catalog from host")
        // The query connects /ws/desktop if it is down; close it again once idle (P0-7).
        armDesktopSocketIdleClose()
        viewModelScope.launch(sendDispatcher) {
            val message = JSONObject().apply { put("type", "desktop_display_query") }
            RemexCoreClient.SendMessage(message.toString()).getOrNull()
        }
    }

    /** If the catalog doesn't arrive promptly, start anyway in legacy (host-default) mode. */
    private fun scheduleCatalogTimeoutFallback() {
        catalogTimeoutJob?.cancel()
        catalogTimeoutJob =
                viewModelScope.launch {
                    delay(4000)
                    if (pendingStreamStart && !displaysLoaded) {
                        Log.w(TAG, "Display catalog timed out — starting in legacy mode")
                        actuallyStartStreaming()
                    }
                }
    }

    private fun handleDisplayCatalog(catalogJson: String) {
        // A reply proves the socket is open, including one the query reopened after an idle close
        // had already run; re-arm so that socket closes too (P0-7). Armed BEFORE any start below,
        // which then takes the socket over and disarms it.
        armDesktopSocketIdleClose()
        try {
            val json = JSONObject(catalogJson)
            val modes = supportedCaptureModes(json)
            val arr = json.optJSONArray("displays")
            val options = mutableListOf<DisplayTargetOption>()
            val displayCount = arr?.length() ?: 0

            if (arr != null && offersMonitorTargets(modes)) {
                for (i in 0 until displayCount) {
                    val d = arr.optJSONObject(i) ?: continue
                    val displayId = d.optString("displayId")
                    if (displayId.isBlank()) continue
                    val persistentKey = d.optString("persistentDisplayKey").takeIf { it.isNotBlank() }
                    val isPrimary = d.optBoolean("isPrimary", false)
                    val label =
                            if (isPrimary)
                                    getApplication<Application>()
                                            .getString(R.string.remote_desktop_display_primary)
                            else
                                    getApplication<Application>()
                                            .getString(R.string.remote_desktop_display_numbered, i + 1)
                    options.add(
                            DisplayTargetOption(
                                    token = "monitor:$displayId",
                                    label = label,
                                    captureMode = "Monitor",
                                    displayId = displayId,
                                    isPrimary = isPrimary,
                                    persistentKey = persistentKey
                            )
                    )
                }
            }

            // Offer the combined "both screens" view when the host supports it and there is
            // more than one physical display to combine.
            if (offersVirtualTarget(modes, displayCount)) {
                options.add(
                        DisplayTargetOption(
                                token = "virtual",
                                label =
                                        getApplication<Application>()
                                                .getString(R.string.remote_desktop_display_both),
                                captureMode = "VirtualDesktop",
                                displayId = null,
                                isPrimary = false
                        )
                )
            }

            if (options.isEmpty()) {
                Log.w(TAG, "Display catalog had no usable targets (modes=$modes)")

                // Clear rather than keep the previous host's list. Targets are deliberately RETAINED
                // across a stop or disconnect so the picker does not blank out, but this is a fresh
                // catalog that offers nothing — and a stale monitor:<id> left selected here would be
                // sent to a host that cannot serve Monitor at all, producing exactly the rejection
                // this gating exists to prevent. Reachable by reconnecting to a degraded host after a
                // monitor-capable one; harmless before, because this branch was effectively dead
                // until the gating above made it the normal path for such a host. (RemEx-e1x4)
                _displayTargets.value = emptyList()
                _selectedDisplayToken.value = ""

                if (pendingStreamStart) actuallyStartStreaming()
                return
            }

            Log.i(
                    TAG,
                    "Display catalog received: $displayCount display(s), ${options.size} option(s), modes=$modes"
            )
            _displayTargets.value = options

            // Resolve the selection: remembered choice → primary monitor → first option.
            val resolved =
                    options.firstOrNull { matchesRememberedTarget(it, desiredDisplayTarget) }
                            ?: options.firstOrNull {
                                it.captureMode == "Monitor" && it.isPrimary
                            }
                            ?: options.first()
            _selectedDisplayToken.value = resolved.token
            displaysLoaded = true

            if (pendingStreamStart) {
                actuallyStartStreaming()
            }
        } catch (e: Exception) {
            Log.w(TAG, "Failed to parse display catalog", e)
            if (pendingStreamStart) actuallyStartStreaming()
        }
    }

    private fun selectedDisplayOption(): DisplayTargetOption? =
            _displayTargets.value.firstOrNull { it.token == _selectedDisplayToken.value }

    /**
     * Selects a remote display/capture target. Persists the choice and, if a stream is active,
     * restarts it on the new target (the host re-captures the chosen surface).
     */
    fun selectDisplayTarget(token: String) {
        val option = _displayTargets.value.firstOrNull { it.token == token } ?: return
        if (option.token == _selectedDisplayToken.value) return

        _selectedDisplayToken.value = option.token
        val remembered = rememberedTargetFor(option)
        desiredDisplayTarget = remembered

        // Only WRITE when there is something worth remembering. On a host too old to send a stable
        // key this is empty, and storing it would wipe a good key the user set on another PC — the
        // preference is global, not per-host. Skipping the write is behaviourally identical in this
        // session (nothing here matches a key the host does not send, so it falls to primary either
        // way) and keeps the good value for when they connect to the updated machine again.
        if (remembered.isNotEmpty()) {
            viewModelScope.launch { settingsManager.saveRemoteDesktopDisplayTarget(remembered) }
        }

        // The old target's shapes are dead weight; the host force-sends the current shape when
        // the stream restarts on the new one (P0-20).
        cursorShapeCache.clear()

        if (_isStreaming.value) {
            restartStreamWithCurrentTarget()
        }
    }

    // Perf audit P0-4: tracked so pauseStreamForBackground can cancel a restart sitting in its
    // 200ms delay - otherwise a background/foreground flip lands mid-delay, actuallyStartStreaming
    // reads isForeground=true just before the pause flips it, and the stream starts (and re-arms
    // the watchdog) in the background.
    private var restartJob: Job? = null

    private fun restartStreamWithCurrentTarget() {
        restartJob = viewModelScope.launch(sendDispatcher) {
            reconnectJob?.cancel()
            reconnectAttempts = 0
            if (RemexCoreClient.isLibraryLoaded) {
                RemexCoreClient.StopDesktopStream().getOrNull()
            }
            // Give the host a moment to tear down the previous capture session.
            delay(200)
            // On Main, not sendDispatcher: cancelling this job only helps while it's suspended in
            // the delay above - once past it, actuallyStartStreaming() has no suspension point of
            // its own, so running it on Main serializes it with pauseStreamForBackground (also
            // Main), closing the window where this could read isForeground=true and start the
            // stream (and re-arm the watchdog) just as the app backgrounds.
            withContext(Dispatchers.Main) { actuallyStartStreaming() }
        }
    }

    fun stopStreaming() {
        // Release any latched PC-key modifiers before tearing the session down so a LOCKED
        // Ctrl/Alt/Shift/Win never leaves a key stuck down on the host (RemEx-yi8o).
        releaseAllModifiers()

        reconnectJob?.cancel()
        reconnectJob = null
        // A display switch's restart may still be in its 200ms delay; without this a manual Stop
        // could be immediately undone by that pending restart bringing the stream back.
        restartJob?.cancel()
        restartJob = null
        reconnectAttempts = maxReconnectAttempts // Prevent auto-reconnect after manual stop
        decodeStallRestarts = 0 // Manual stop ends the episode; the next session gets fresh restarts (RemEx-vj7b)
        connectFailures = 0 // Likewise: the user acted, so the next attempt starts with a full budget (RemEx-nl0z)
        backgroundGate.cancelResume() // A deliberate stop must not come back on the next foreground (P0-4)
        cancelFrameWatchdog()

        catalogTimeoutJob?.cancel()
        catalogTimeoutJob = null
        pendingStreamStart = false
        // Re-query the catalog on the next start so the target list / primary reflects the
        // host's current monitor configuration. The last-known list stays visible in the UI.
        displaysLoaded = false

        // Set streaming to false FIRST so the UI stops referencing the frame,
        // then clear the frame reference.
        _isStreaming.value = false
        recycleCurrentFrame()
        cursorShapeCache.clear() // P0-20

        // StopDesktopStream disconnects too, so no side-request socket is left open (P0-7).
        forgetDesktopSideSocket()
        if (RemexCoreClient.isLibraryLoaded) {
            RemexCoreClient.StopDesktopStream().getOrNull()
        }
    }

    private var accumulatedX = 0f
    private var accumulatedY = 0f

    /**
     * Sends a pre-serialized `desktop_pointer_batch` JSON envelope to the host. Called by the raw
     * stylus input path in the Screen composable.
     *
     * @param batchJson A fully-formed JSON string from [RemoteDesktopPointerSerializer.toBatchJson]
     * .
     */
    fun sendPointerBatch(batchJson: String) {
        if (!_capabilityState.value.supportsInputSimulation) return
        startPointerSenderIfNeeded()
        // UNLIMITED, so this cannot fail or block the input thread.
        pointerBatchQueue.trySend(batchJson)
    }

    /**
     * Starts the single consumer that drains [pointerBatchQueue], once.
     *
     * Started on first send rather than from an initializer or `init` block ON PURPOSE. Kotlin runs
     * initializers in declaration order, and this class already has an `init` that reaches the send
     * path synchronously - a null dispatcher there was a real defect caught in review, which is why
     * `SendDispatcherDeclarationOrderTest` exists. Starting lazily means this cannot participate in
     * that hazard at all, whatever anyone later declares above it.
     */
    private fun startPointerSenderIfNeeded() {
        if (!pointerSenderStarted.compareAndSet(false, true)) return

        viewModelScope.launch(sendDispatcher) {
            for (batchJson in pointerBatchQueue) {
                if (!RemexCoreClient.isLibraryLoaded) continue
                // runCatching buys back the failure isolation the old launch-per-event had for
                // free: viewModelScope is a SupervisorJob, so one throwing send could not affect
                // the next. One consumer instead of thousands means an escaping Throwable would
                // end the loop PERMANENTLY - and pointerSenderStarted stays true, so it would
                // never restart, killing pointer input for the rest of this ViewModel's life with
                // nothing surfaced on either side. Nothing here is expected to throw
                // (SendDesktopPointerBatch already returns a Result), which is exactly why the
                // failure mode would be invisible if it ever did.
                runCatching { RemexCoreClient.SendDesktopPointerBatch(batchJson) }
            }
        }
    }

    fun sendMouseMove(deltaX: Float, deltaY: Float) {
        accumulatedX += deltaX
        accumulatedY += deltaY

        val intX = accumulatedX.toInt()
        val intY = accumulatedY.toInt()

        if (intX != 0 || intY != 0) {
            sendInput(
                    JSONObject().apply {
                        put("eventType", "mouseMove")
                        put("deltaX", intX)
                        put("deltaY", intY)
                    }
            )
            accumulatedX -= intX
            accumulatedY -= intY
        }
    }

    fun sendMouseScroll(deltaX: Int, deltaY: Int) {
        sendInput(
                JSONObject().apply {
                    put("eventType", "mouseScroll")
                    put("deltaX", deltaX)
                    put("deltaY", deltaY)
                }
        )
    }

    fun sendMouseClick(button: Int) {
        sendInput(
                JSONObject().apply {
                    put("eventType", "mouseClick")
                    put("button", button)
                }
        )
    }

    fun sendMouseDown(button: Int, x: Int? = null, y: Int? = null) {
        sendInput(
                JSONObject().apply {
                    put("eventType", "mouseDown")
                    put("button", button)
                    if (x != null) put("x", x)
                    if (y != null) put("y", y)
                }
        )
    }

    fun sendMouseUp(button: Int) {
        sendInput(
                JSONObject().apply {
                    put("eventType", "mouseUp")
                    put("button", button)
                }
        )
    }

    fun sendMouseAbsolute(x: Int, y: Int) {
        sendInput(
                JSONObject().apply {
                    put("eventType", "mouseMove")
                    put("x", x)
                    put("y", y)
                }
        )
    }

    fun sendMouseAbsoluteClick(button: Int, x: Int, y: Int) {
        sendInput(
                JSONObject().apply {
                    put("eventType", "mouseClick")
                    put("button", button)
                    put("x", x)
                    put("y", y)
                }
        )
    }

    fun sendText(text: String) {
        if (text.isEmpty()) return
        sendInput(
                JSONObject().apply {
                    put("eventType", "typeText")
                    put("text", text)
                }
        )
        spendArmedModifiers()
    }

    private fun sendKeyEvent(eventType: String, keyCode: Int) {
        sendInput(
                JSONObject().apply {
                    put("eventType", eventType)
                    put("keyCode", keyCode)
                }
        )
    }

    /**
     * Sends a key press, automatically wrapping it with any ARMED or LOCKED PC-key modifiers
     * (Ctrl/Alt/Shift/Win) currently latched via [cycleModifier] (RemEx-yi8o). A modifier not
     * already held physically down is pressed first; LOCKED modifiers stay down afterwards, ARMED
     * modifiers are released and reset to OFF once this key has been sent. Modifier keycodes
     * themselves are never wrapped — they are only latched through [cycleModifier], not this
     * function.
     */
    fun sendKeyPress(keyCode: Int) {
        if (keyCode in MODIFIER_VIRTUAL_KEY_CODES) {
            sendKeyEvent("keyDown", keyCode)
            sendKeyEvent("keyUp", keyCode)
            return
        }

        val chord =
                computeChordApplication(
                        modifierStates = _modifierStates.value,
                        physicallyDownModifiers = physicallyDownModifiers,
                        keyCode = keyCode,
                        modifierVirtualKeyCodes = MODIFIER_VIRTUAL_KEY_CODES
                )
        chord.toPress.forEach { vk ->
            physicallyDownModifiers.add(vk)
            sendKeyEvent("keyDown", vk)
        }

        sendKeyEvent("keyDown", keyCode)
        sendKeyEvent("keyUp", keyCode)

        if (chord.toRelease.isNotEmpty()) {
            chord.toRelease.forEach { vk ->
                physicallyDownModifiers.remove(vk)
                sendKeyEvent("keyUp", vk)
            }
            _modifierStates.value = chord.nextModifierStates
        }
    }

    /**
     * Cycles a PC-key modifier through OFF → ARMED → LOCKED → OFF (RemEx-yi8o). Transitioning into
     * LOCKED presses the key down on the host immediately and holds it; transitioning out of
     * LOCKED releases it. ARMED presses nothing yet — [sendKeyPress] applies it lazily to the very
     * next non-modifier key.
     */
    fun cycleModifier(vk: Int) {
        val current = _modifierStates.value[vk] ?: ModifierState.OFF
        val next =
                when (current) {
                    ModifierState.OFF -> ModifierState.ARMED
                    ModifierState.ARMED -> ModifierState.LOCKED
                    ModifierState.LOCKED -> ModifierState.OFF
                }

        when (next) {
            ModifierState.LOCKED -> {
                if (physicallyDownModifiers.add(vk)) {
                    sendKeyEvent("keyDown", vk)
                }
            }
            ModifierState.OFF -> {
                if (physicallyDownModifiers.remove(vk)) {
                    sendKeyEvent("keyUp", vk)
                }
            }
            ModifierState.ARMED -> Unit // Not physically pressed yet.
        }

        _modifierStates.update { it + (vk to next) }
    }

    /**
     * Releases every latched PC-key modifier — sending keyUp for anything physically held down on
     * the host and resetting all latch state to OFF. Called whenever the desktop session ends
     * (manual stop, disconnect, or ViewModel clear) so a LOCKED modifier never leaves a key stuck
     * down on the host after the session goes away (RemEx-yi8o).
     */
    fun releaseAllModifiers() {
        physicallyDownModifiers.toList().forEach { vk -> sendKeyEvent("keyUp", vk) }
        physicallyDownModifiers.clear()
        if (_modifierStates.value.isNotEmpty()) {
            _modifierStates.value = emptyMap()
        }
    }

    /**
     * Resets every ARMED (one-shot) PC-key modifier to OFF without touching LOCKED ones and
     * without sending any key events — ARMED modifiers are never physically held down
     * (RemEx-rimh). Text injection bypasses key events entirely, so an ARMED modifier can never
     * apply to it; its one-shot chance is spent, and leaving it latched would silently attach it
     * to a later, unrelated keystroke.
     */
    private fun spendArmedModifiers() {
        if (_modifierStates.value.none { it.value == ModifierState.ARMED }) return
        _modifierStates.update { states ->
            states.mapValues { (_, state) ->
                if (state == ModifierState.ARMED) ModifierState.OFF else state
            }
        }
    }

    fun getHostScreenSize(): Pair<Int, Int> = Pair(hostScreenWidth, hostScreenHeight)
    fun getHostDesktopOffset(): Pair<Int, Int> = Pair(hostDesktopLeft, hostDesktopTop)

    fun queryWindows(searchText: String = "", includeAllDesktops: Boolean = true, limit: Int = 25) {
        if (!_capabilityState.value.supportsAdvancedWindowControl) {
            _windowActionError.value = getApplication<Application>().getString(R.string.remote_desktop_advanced_window_control_unavailable)
            return
        }

        // Connects /ws/desktop if it is down; idle-closed like the catalog preload (P0-7).
        armDesktopSocketIdleClose()
        viewModelScope.launch(sendDispatcher) {
            val message =
                    JSONObject().apply {
                        put("type", "desktop_window_query")
                        put(
                                "desktopWindowQuery",
                                JSONObject().apply {
                                    put(
                                            "requestId",
                                            java.util.UUID.randomUUID().toString().replace("-", "")
                                    )
                                    put("searchText", searchText)
                                    put("limit", limit.coerceIn(1, 100))
                                    put("includeAllDesktops", includeAllDesktops)
                                }
                        )
                    }
            RemexCoreClient.SendMessage(message.toString()).getOrNull()
        }
    }

    fun activateWindow(windowId: String) = sendWindowAction("activate", windowId)
    fun raiseWindow(windowId: String) = sendWindowAction("raise", windowId)
    fun minimizeWindow(windowId: String) = sendWindowAction("minimize", windowId)
    fun closeWindow(windowId: String) = sendWindowAction("close", windowId)

    fun resizeWindow(windowId: String, width: Int, height: Int) =
            sendWindowAction("resize", windowId) {
                put("width", width)
                put("height", height)
            }

    fun moveWindowToDesktop(windowId: String, desktopNumber: Int) =
            sendWindowAction("move_to_desktop", windowId) { put("desktopNumber", desktopNumber) }

    private fun pushConfigIfStreaming() {
        if (!_isStreaming.value || !RemexCoreClient.isLibraryLoaded) {
            return
        }

        try {
            val message =
                    JSONObject().apply {
                        put("type", "desktop_config")
                        put("desktopConfig", buildConfigJson())
                    }
            RemexCoreClient.SendMessage(message.toString()).getOrNull()
        } catch (e: Exception) {
            Log.w(TAG, "Failed to push config update", e)
        }
    }

    /**
     * Decodes a desktop_cursor_shape message (raw BGRA8888 pixels, base64 in JSON) into an
     * ImageBitmap and caches it by shape serial. If the shape is the one the current cursor state is
     * waiting on, it becomes the active overlay bitmap immediately.
     */
    /**
     * Decodes an incoming cursor shape and publishes it.
     *
     * **THE DECODE IS OFF THE MAIN THREAD AND THE PUBLISH IS ON IT (RemEx-z2db8).** This collector
     * runs in `viewModelScope`, which is `Dispatchers.Main.immediate`, and the work below is a
     * Base64 decode plus a `width * height` per-pixel repack. That is not the 1Hz hygiene the rest
     * of RemEx-cite describes: cursor shapes change whenever the pointer crosses a UI element on the
     * host, so it fires on ordinary mouse movement, and it scales with the cursor — a 32x32 cursor
     * is a thousand iterations, a high-DPI 256x256 one is sixty-five thousand plus a quarter-megabyte
     * decode. All of it on the thread composing the frame the user is watching.
     *
     * ONLY THE CPU WORK MOVED. The assignments stay where they were, because `collect` is sequential
     * and a `withContext` inside it does not reorder emissions — which matters here, since the serial
     * decides which shape is active and applying two out of order would leave the wrong cursor on
     * screen. `cursorShapeCache` is synchronized and the three destinations are StateFlows,
     * so none of this needed new synchronisation; it needed the heavy part to stop running on Main.
     */
    private suspend fun handleCursorShape(shapeJson: String) {
        try {
            val decoded = withContext(Dispatchers.Default) { decodeCursorShape(shapeJson) } ?: return

            cursorShapeCache[decoded.serial] = decoded.entry
            if (decoded.serial == activeCursorShapeSerial) {
                _cursorShapeBitmap.value = decoded.entry.bitmap
                _cursorHotspotX.value = decoded.entry.hotspotX
                _cursorHotspotY.value = decoded.entry.hotspotY
            }
        } catch (e: Exception) {
            Log.w(TAG, "Failed to decode cursor shape", e)
        }
    }

    /** A decoded shape and the serial it answers to. */
    private data class DecodedCursorShape(val serial: Long, val entry: CursorShapeEntry)

    /**
     * The pure decode half: JSON in, bitmap out, nothing touched that the UI owns.
     *
     * Separated so the expensive part has somewhere to run that is not Main. Returns null for every
     * shape that cannot be used, which is what the caller's early returns used to express.
     */
    private fun decodeCursorShape(shapeJson: String): DecodedCursorShape? {
        val json = JSONObject(shapeJson)
        val serial = json.optLong("shapeSerial", -1L)
        val width = json.optInt("width", 0)
        val height = json.optInt("height", 0)
        if (width <= 0 || height <= 0) return null
        val hotspotX = json.optInt("hotspotX", 0)
        val hotspotY = json.optInt("hotspotY", 0)
        val b64 = json.optString("shapeBytes", "")
        if (b64.isEmpty()) return null
        val bgra = Base64.decode(b64, Base64.DEFAULT)
        if (bgra.size < width * height * 4) return null

        // BGRA8888 -> ARGB int pixels (Android Bitmap.Config.ARGB_8888 expects packed ARGB ints).
        val pixels = IntArray(width * height)
        var src = 0
        for (dst in pixels.indices) {
            val b = bgra[src].toInt() and 0xFF
            val g = bgra[src + 1].toInt() and 0xFF
            val r = bgra[src + 2].toInt() and 0xFF
            val a = bgra[src + 3].toInt() and 0xFF
            pixels[dst] = (a shl 24) or (r shl 16) or (g shl 8) or b
            src += 4
        }

        val bitmap = Bitmap.createBitmap(pixels, width, height, Bitmap.Config.ARGB_8888)
        return DecodedCursorShape(serial, CursorShapeEntry(bitmap.asImageBitmap(), hotspotX, hotspotY))
    }

    /**
     * Applies a desktop_cursor_state update: live position + visibility, and selects the active shape
     * by serial. Visibility is carried by [hostCursorVisible]; coordinates stay in raw host
     * (virtual-desktop) space, which is legitimately negative on monitors left of/above the primary.
     */
    private fun handleCursorState(stateJson: String) {
        try {
            val json = JSONObject(stateJson)
            val visible = json.optBoolean("visible", true)
            _hostCursorVisible.value = visible
            if (visible) {
                _hostCursorX.value = json.optInt("x", 0).toFloat()
                _hostCursorY.value = json.optInt("y", 0).toFloat()
            }
            _hostCursor.value = HostCursorSample(_hostCursorX.value, _hostCursorY.value, visible)
            val serial = json.optLong("shapeSerial", -1L)
            activeCursorShapeSerial = serial
            // Swap in the cached shape for this serial if we already have it; otherwise the shape
            // collector will swap it in when the matching desktop_cursor_shape arrives.
            cursorShapeCache[serial]?.let { entry ->
                _cursorShapeBitmap.value = entry.bitmap
                _cursorHotspotX.value = entry.hotspotX
                _cursorHotspotY.value = entry.hotspotY
            }
        } catch (e: Exception) {
            Log.w(TAG, "Failed to parse cursor state", e)
        }
    }

    /**
     * RD-E: parse the 32-byte binary "RDXC" cursor-position packet (little-endian) with zero
     * JSONObject/String allocation on the 60–90 Hz hot path. Layout: magic[4] version[1] flags[1]
     * reserved[2] X[int32] Y[int32] shapeSerial[int64] streamSerial[int64]. Mirrors handleCursorState.
     */
    private fun handleCursorBinary(packet: ByteArray) {
        if (packet.size < 32) return
        try {
            val buf = java.nio.ByteBuffer.wrap(packet).order(java.nio.ByteOrder.LITTLE_ENDIAN)
            val visible = (buf.get(5).toInt() and 0x1) != 0
            val x = buf.getInt(8)
            val y = buf.getInt(12)
            val shapeSerial = buf.getLong(16)
            _hostCursorVisible.value = visible
            if (visible) {
                _hostCursorX.value = x.toFloat()
                _hostCursorY.value = y.toFloat()
            }
            _hostCursor.value = HostCursorSample(_hostCursorX.value, _hostCursorY.value, visible)
            activeCursorShapeSerial = shapeSerial
            // Swap in the cached shape for this serial if present; the shape collector swaps it in later
            // when the matching desktop_cursor_shape (still JSON) arrives.
            cursorShapeCache[shapeSerial]?.let { entry ->
                _cursorShapeBitmap.value = entry.bitmap
                _cursorHotspotX.value = entry.hotspotX
                _cursorHotspotY.value = entry.hotspotY
            }
        } catch (e: Exception) {
            Log.w(TAG, "Failed to parse binary cursor packet", e)
        }
    }

    private fun persistDesktopDefaults() {
        viewModelScope.launch {
            settingsManager.saveRemoteDesktopDefaults(
                    quality = _configState.value.quality,
                    targetFps = _configState.value.targetFps,
                    scale = _configState.value.scale,
                    preset = _configState.value.preset.id
            )
        }
    }

    private fun buildConfigJson(): JSONObject {
        return JSONObject().apply {
            // Adaptive capture-scale (Phase 5, RemEx-eo0f) is the user's opt-in switch in the settings
            // sheet, default OFF (live-check D3): changing the capture scale mid-stream resizes the
            // encoded frame, which makes this client rebuild its SurfaceView + H.264 decoder each time
            // (a brief hitch per step). The presets' fixed scale stays the stable default.
            putDesktopStreamSettings(this, _configState.value)
            // The client renders the true native cursor itself from the streamed cursor SHAPE
            // (desktop_cursor_shape, real BGRA pixels) positioned by the live desktop_cursor_state.
            // Host-side compositing is left off so the cursor never freezes on mouse-only frames
            // (the host re-encodes only when the desktop changes). The host gates on the
            // supportsCursorShape capability below and falls back to compositing for legacy clients.
            put("drawCursor", false)

            // Cursor/frame-envelope capabilities are always advertised — they're independent of
            // display-target selection. supportsDisplaySelection (and desktopProtocolVersion,
            // captureMode) stay gated on a resolved catalog option: the host's
            // TryApplyCaptureTarget rejects stream start with "Select a desktop target" if
            // SupportsDisplaySelection is advertised without an explicit target, so those three
            // fields must only appear together.
            put(
                    "clientCapabilities",
                    JSONObject().apply {
                        val option = selectedDisplayOption()
                        put("supportsDisplaySelection", option != null)
                        // The client now parses the host's per-frame codec/serial envelope, so the
                        // host tags every frame and the client routes by the frame's own codec —
                        // fixing the mid-codec-switch misroute. Target switch stays off (separate
                        // capability), so the host never resets the stream serial mid-flight. (RemEx-w5v)
                        put("supportsFrameEnvelope", true)
                        put("supportsTargetSwitch", false)
                        put("supportsCursorState", true)
                        put("supportsCursorShape", true)
                        // RD-E: receive cursor position as a binary packet (no JSON/GC at 60–90 Hz).
                        put("supportsBinaryCursor", true)
                        // We treat stopped_by_host as final (isStoppedByHostError), so the PC tells us
                        // in-band and skips the one-minute hold it keeps for retrying clients (RemEx-vvzv5).
                        put("supportsStopNotice", true)
                    }
            )
            val option = selectedDisplayOption()
            if (option != null) {
                put("desktopProtocolVersion", 1)
                put("captureMode", option.captureMode)
                if (option.displayId != null) {
                    put("displayId", option.displayId)
                }
            }
        }
    }

    private fun sendInput(input: JSONObject) {
        // ONE OF THE TWO PLACES INPUT LEAVES THIS CLASS, the other being sendPointerBatch. Gating
        // here rather than at each caller is what makes the guard total: mouse, keyboard, scroll and
        // typed text all funnel through this, so a future input kind is covered by construction
        // instead of by remembering (RemEx-q9zw).
        if (!_capabilityState.value.supportsInputSimulation) return

        val message =
                JSONObject().apply {
                    put("type", "desktop_input")
                    put("inputEvent", input)
                }
        startInputSenderIfNeeded()
        // UNLIMITED, so this cannot fail or block the caller (main thread for most input sources).
        inputQueue.trySend(message.toString())
    }

    /**
     * Starts the single consumer that drains [inputQueue], once. Same lazy-start-on-first-send
     * reasoning as [startPointerSenderIfNeeded] — see that function's doc.
     */
    private fun startInputSenderIfNeeded() {
        if (!inputSenderStarted.compareAndSet(false, true)) return

        viewModelScope.launch(sendDispatcher) {
            for (messageJson in inputQueue) {
                if (!RemexCoreClient.isLibraryLoaded) continue
                // Same failure-isolation reasoning as startPointerSenderIfNeeded: one consumer means
                // an escaping Throwable would kill input for this ViewModel's life, so it's caught
                // per-message even though SendMessage already returns a Result.
                runCatching { RemexCoreClient.SendMessage(messageJson).getOrNull() }
            }
        }
    }

    /**
     * Asks the host to emit an on-demand keyframe (IDR). Called by the H.264 decoder when it drops
     * input or recovers from a transient codec error, so the stream resyncs from the next IDR instead
     * of staying corrupt for up to a full GOP. Additive + backward-compatible: legacy hosts that don't
     * recognize the message type simply ignore it (no protocolVersion bump). (RemEx-bqc)
     */
    fun requestKeyframe() {
        viewModelScope.launch(sendDispatcher) {
            if (!RemexCoreClient.isLibraryLoaded || !_isStreaming.value) {
                return@launch
            }
            val message =
                    JSONObject().apply { put("type", "desktop_keyframe_request") }
            RemexCoreClient.SendMessage(message.toString()).getOrNull()
        }
    }

    /** How long the "asked your PC again" confirmation stays on screen before clearing itself. */
    private val inputRetryNoticeVisibleMs = 4_000L

    private var inputRetryNoticeJob: Job? = null

    /**
     * User-initiated re-ask of the desktop input-permission prompt (RemEx-5bwpv). Sends
     * [DESKTOP_INPUT_PERMISSION_RETRY] so a Linux host re-shows the portal's input-permission dialog,
     * for when the user declined it or was not at the PC when it appeared.
     *
     * **DELIBERATELY NOT AUTOMATIC.** Connor decided 2026-08-20 this stays user-initiated only: no
     * retry on session start, session end, or reconnect. `attemptReconnect()` already fires on every
     * stream error, and an automatic re-arm riding along with it would put a permission dialog back
     * in front of the user on every reconnect - worse than the restart this replaces.
     *
     * Mirrors [requestKeyframe]'s guard and message shape exactly: same dispatcher, same
     * library-loaded + streaming check, same bare `type`-only message.
     *
     * **DELIBERATELY DOES NOT CLEAR [inputUnavailable].** The first version of this cleared the
     * banner the moment the retry message was handed to [sendDispatcher] — not gated on the send
     * succeeding, let alone on the host re-arming. Nothing ever tells the phone the host succeeded:
     * `DesktopErrorCodes.InputUnavailable` is reported at most once per session on the host
     * (`Interlocked.Exchange` in `ReportInputSilentlyDroppedOnceAsync`). So an old host that does
     * not understand the retry message, or a send that never left the phone, would leave the banner
     * gone and the "asked your PC again" pill asserting something false, with nothing indicating for
     * the rest of the session that input was still dead. A visible-stale banner beats a silently
     * missing one, and there is no success signal to gate a clear on instead. If one is ever added,
     * clear on THAT, never on the tap.
     */
    fun retryInputPermission() {
        viewModelScope.launch(sendDispatcher) {
            if (!RemexCoreClient.isLibraryLoaded || !_isStreaming.value) {
                return@launch
            }
            val message =
                    JSONObject().apply { put("type", DESKTOP_INPUT_PERMISSION_RETRY) }
            RemexCoreClient.SendMessage(message.toString()).getOrNull()
        }
        inputRetryNoticeJob?.cancel()
        inputRetryNoticeJob =
                viewModelScope.launch {
                    _inputRetryNotice.value =
                            getApplication<Application>().getString(R.string.rd_input_retry_sent)
                    delay(inputRetryNoticeVisibleMs)
                    _inputRetryNotice.value = null
                }
    }

    private fun sendWindowAction(
            action: String,
            windowId: String,
            configure: JSONObject.() -> Unit = {}
    ) {
        if (!_capabilityState.value.supportsAdvancedWindowControl) {
            _windowActionError.value = getApplication<Application>().getString(R.string.remote_desktop_advanced_window_control_unavailable)
            return
        }

        // Connects /ws/desktop if it is down; idle-closed like the catalog preload (P0-7).
        armDesktopSocketIdleClose()
        viewModelScope.launch(sendDispatcher) {
            val actionJson =
                    JSONObject().apply {
                        put("requestId", java.util.UUID.randomUUID().toString().replace("-", ""))
                        put("action", action)
                        put("windowId", windowId)
                        configure()
                    }

            val message =
                    JSONObject().apply {
                        put("type", "desktop_window_action")
                        put("desktopWindowAction", actionJson)
                    }

            RemexCoreClient.SendMessage(message.toString()).getOrNull()
        }
    }

    override fun onCleared() {
        super.onCleared()
        reconnectJob?.cancel()
        stopStreaming()
        recycleCurrentFrame()
        activeH264Decoder?.release()
        activeH264Decoder = null
        // viewModelScope is already cancelled, so the collector above cannot release it.
        ConnectionActivity.release(ConnectionActivity.REMOTE_DESKTOP)
    }
}
