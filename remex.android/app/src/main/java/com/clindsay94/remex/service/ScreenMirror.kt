package com.clindsay94.remex.service

import android.app.Activity
import android.app.KeyguardManager
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.util.Log
import android.widget.Toast
import androidx.annotation.StringRes
import com.clindsay94.remex.R
import com.clindsay94.remex.RemexClientManager
import com.clindsay94.remex.RemexCoreClient
import com.clindsay94.remex.data.SettingsManager
import com.clindsay94.remex.screenmirror.MirrorCapture
import com.clindsay94.remex.screenmirror.MirrorConsentPrompt
import com.clindsay94.remex.screenmirror.MirrorConsentPrompter
import com.clindsay94.remex.screenmirror.MirrorControlSender
import com.clindsay94.remex.screenmirror.MirrorDevice
import com.clindsay94.remex.screenmirror.MirrorLimits
import com.clindsay94.remex.screenmirror.MirrorPreset
import com.clindsay94.remex.screenmirror.MirrorScheduler
import com.clindsay94.remex.screenmirror.MirrorSettings
import com.clindsay94.remex.screenmirror.MirrorState
import com.clindsay94.remex.screenmirror.MirrorStopReason
import com.clindsay94.remex.screenmirror.MirrorStreamConfig
import com.clindsay94.remex.screenmirror.ScreenMirrorController
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

/** The prompt the consent host shows; [surfaced] is false while it waits behind its notification. */
internal data class PendingConsent(val prompt: MirrorConsentPrompt, val surfaced: Boolean)

/**
 * The process's one [ScreenMirrorController], wired to real ports (plan B-T5): `/ws` sends, the
 * keyguard and battery, the consent host, [ScreenMirrorService], coroutine timers and settings.
 */
internal object ScreenMirror {
    private const val TAG = "ScreenMirror"

    // Every controller call runs here: its sends are blocking JNI calls, and one thread keeps
    // messages, timers, signals and the consent answers in order.
    @OptIn(ExperimentalCoroutinesApi::class)
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO.limitedParallelism(1))
    private val main = Handler(Looper.getMainLooper())

    @Volatile private var appContext: Context? = null
    @Volatile private var clientId: String? = null
    @Volatile private var pickOneApp = false
    @Volatile private var lastPrompt: MirrorConsentPrompt? = null

    private data class Grant(val requestId: String, val resultCode: Int, val data: Intent)

    /** Held only between Android's dialog answering and [MirrorCapture.start] taking it. */
    @Volatile private var grant: Grant? = null
    @Volatile private var plan: Pair<String, ScreenMirrorPlan>? = null

    private val _consent = MutableStateFlow<PendingConsent?>(null)
    val consent: StateFlow<PendingConsent?> = _consent.asStateFlow()

    private val encoderAvailable: Boolean by lazy { runCatching { pickAvcEncoder() != null }.getOrDefault(false) }

    private val sender = MirrorControlSender { json -> RemexCoreClient.SendMessage(json).isSuccess }

    private val device: MirrorDevice =
        object : MirrorDevice {
            override fun isLocked(): Boolean =
                appContext?.getSystemService(KeyguardManager::class.java)?.isKeyguardLocked ?: true

            override fun batteryPercent(): Int = battery()?.percent ?: 100

            override fun isCharging(): Boolean = battery()?.charging ?: false

            override fun hasEncoder(): Boolean = encoderAvailable
        }

    private val prompter: MirrorConsentPrompter =
        object : MirrorConsentPrompter {
            override fun show(p: MirrorConsentPrompt) {
                lastPrompt = p
                val foreground = RemexClientManager.appForeground.value
                // A phone-started share opened RemEx itself (tile, Home), so its prompt counts as
                // surfaced even when the PC's request beats the activity's start.
                _consent.value = PendingConsent(p, surfaced = foreground || p.skipRemExStep)
                if (!foreground) appContext?.let { ScreenMirrorNotifications.postRequest(it, p) }
            }

            override fun dismiss(requestId: String) = clearConsent(requestId)

            override fun showPcDidNotAnswer() = toast(R.string.screen_share_pc_no_answer)
        }

    private val capture: MirrorCapture =
        object : MirrorCapture {
            override fun start(sessionId: String, token: String, pickOneApp: Boolean, limits: MirrorLimits) {
                val context = appContext
                val granted = grant?.takeIf { it.requestId == sessionId }
                grant = null
                val connection = RemexClientManager.connectedHost.value
                val id = clientId
                if (context == null || granted == null || connection == null || id.isNullOrBlank()) {
                    Log.w(TAG, "Cannot start the screen share: no grant, connection or client id")
                    scope.launch { controller.stop(MirrorStopReason.ERROR) }
                    return
                }
                val pcName = lastPrompt?.takeIf { it.requestId == sessionId }?.pcName.orEmpty()
                plan = sessionId to ScreenMirrorPlan(ChannelTarget(connection.host, connection.port, id), pcName, limits, pickOneApp)
                try {
                    ScreenMirrorService.start(context, granted.resultCode, granted.data, sessionId, token)
                } catch (e: RuntimeException) {
                    Log.e(TAG, "The screen share service did not start", e)
                    plan = null
                    scope.launch { controller.stop(MirrorStopReason.ERROR) }
                }
            }

            override fun stop() {
                // Cleared first: a service still starting finds no plan and stops itself.
                plan = null
                ScreenMirrorService.halt()
            }

            override fun requestKeyframe() = ScreenMirrorService.requestKeyframe()

            override fun tune(fps: Int, bitrateKbps: Int) = ScreenMirrorService.tune(fps, bitrateKbps)

            override fun stepDown(to: MirrorPreset) = ScreenMirrorService.stepDown(to)
        }

    private val scheduler: MirrorScheduler =
        MirrorScheduler { ms, block ->
            val job =
                scope.launch {
                    delay(ms)
                    block()
                }
            MirrorScheduler.Cancel { job.cancel() }
        }

    private val settings: MirrorSettings =
        object : MirrorSettings {
            override fun pickOneApp(): Boolean = this@ScreenMirror.pickOneApp
        }

    val controller: ScreenMirrorController =
        ScreenMirrorController(
            sender = sender,
            device = device,
            prompter = prompter,
            capture = capture,
            scheduler = scheduler,
            settings = settings,
            clock = SystemClock::elapsedRealtime,
        )

    val state: StateFlow<MirrorState> = controller.state

    private val host: ScreenMirrorHost =
        object : ScreenMirrorHost {
            override fun plan(sessionId: String): ScreenMirrorPlan? = plan?.takeIf { it.first == sessionId }?.second

            override fun onCaptureStarted(sessionId: String, config: MirrorStreamConfig) =
                onSession(sessionId) { controller.onCaptureStarted(config) }

            override fun onProjectionStopped(sessionId: String) = onSession(sessionId) { controller.onProjectionStopped() }

            override fun onUplinkClosed(sessionId: String) = onSession(sessionId) { controller.onUplinkClosed() }

            override fun onUserStop(sessionId: String) = onSession(sessionId) { controller.stop(MirrorStopReason.USER) }

            override fun onCaptureFailed(sessionId: String) = onSession(sessionId) { controller.stop(MirrorStopReason.ERROR) }
        }

    /** Once per process, from [RemexClientManager.initialize]; [messages] has no replay, so it subscribes at once. */
    @Synchronized
    fun initialize(context: Context, messages: Flow<String>, isConnected: StateFlow<Boolean>) {
        if (appContext != null) return
        val app = context.applicationContext
        appContext = app
        ScreenMirrorService.host = host
        scope.launch(start = CoroutineStart.UNDISPATCHED) { messages.collect { controller.onMessage(it) } }
        val settingsManager = SettingsManager(app)
        scope.launch { clientId = settingsManager.getOrCreateClientId() }
        scope.launch { settingsManager.screenPickOneAppFlow.collect { pickOneApp = it } }
        ScreenMirrorSignals(app, controller, capture, scope).start(isConnected)
    }

    /** The tile and Home's button: asks the PC to request this phone's screen. */
    fun offerFromPhone(context: Context) {
        val app = context.applicationContext
        // Not initialized means no connection was ever made in this process (a cold tile tap).
        if (appContext == null || !RemexClientManager.isConnected.value) {
            toast(app, R.string.screen_share_not_connected)
            return
        }
        scope.launch {
            if (!device.hasEncoder()) {
                toast(app, R.string.screen_share_unsupported)
                return@launch
            }
            // Refused within 5 s of the last offer or while a share runs: nothing worth saying.
            controller.offer()
        }
    }

    fun stopFromPhone() {
        scope.launch { controller.stop(MirrorStopReason.USER) }
    }

    /** "Not now" on the RemEx step. */
    fun decline(requestId: String) {
        scope.launch {
            clearConsent(requestId)
            controller.onConsentResult(requestId, granted = false)
        }
    }

    /** Android's dialog answered. A grant the controller no longer wants is dropped, never started. */
    fun onProjectionResult(requestId: String, resultCode: Int, data: Intent?) {
        scope.launch {
            clearConsent(requestId)
            val granted = if (resultCode == Activity.RESULT_OK && data != null) Grant(requestId, resultCode, data) else null
            grant = granted
            if (!controller.onConsentResult(requestId, granted != null)) grant = null
        }
    }

    /** The request notification was tapped for [requestId] (already matched by ScreenShareOpenRequests). */
    fun surface(requestId: String) {
        _consent.update { pending -> if (pending?.prompt?.requestId == requestId) pending.copy(surfaced = true) else pending }
        appContext?.let { ScreenMirrorNotifications.cancelRequest(it) }
    }

    private fun clearConsent(requestId: String) {
        _consent.update { pending -> if (pending?.prompt?.requestId == requestId) null else pending }
        appContext?.let { ScreenMirrorNotifications.cancelRequest(it) }
    }

    private fun onSession(sessionId: String, block: () -> Unit) {
        scope.launch {
            val current =
                when (val s = controller.state.value) {
                    is MirrorState.Starting -> s.sessionId
                    is MirrorState.Live -> s.sessionId
                    else -> null
                }
            if (current == sessionId) block()
        }
    }

    private fun battery() =
        appContext?.registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))?.let { ScreenMirrorSignals.batteryFrom(it) }

    private fun toast(@StringRes text: Int) {
        appContext?.let { toast(it, text) }
    }

    private fun toast(context: Context, @StringRes text: Int) {
        main.post { Toast.makeText(context, text, Toast.LENGTH_LONG).show() }
    }
}
