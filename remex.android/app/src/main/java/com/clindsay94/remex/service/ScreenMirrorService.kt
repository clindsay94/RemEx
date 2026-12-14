package com.clindsay94.remex.service

import android.annotation.SuppressLint
import android.app.Notification
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.content.res.Configuration
import android.hardware.display.DisplayManager
import android.media.projection.MediaProjection
import android.media.projection.MediaProjectionManager
import android.os.Handler
import android.os.HandlerThread
import android.os.IBinder
import android.os.PowerManager
import android.os.Process
import android.util.Log
import android.view.Display
import android.view.WindowManager
import androidx.core.app.NotificationCompat
import com.clindsay94.remex.MainActivity
import com.clindsay94.remex.R
import com.clindsay94.remex.data.SettingsManager
import com.clindsay94.remex.screenmirror.CapturedScope
import com.clindsay94.remex.screenmirror.ControlRefusal
import com.clindsay94.remex.screenmirror.ControlSession
import com.clindsay94.remex.screenmirror.InputAdmission
import com.clindsay94.remex.screenmirror.MirrorCapabilities
import com.clindsay94.remex.screenmirror.MirrorFrameQueue
import com.clindsay94.remex.screenmirror.MirrorLimits
import com.clindsay94.remex.screenmirror.MirrorPreset
import com.clindsay94.remex.screenmirror.MirrorStreamConfig
import com.clindsay94.remex.screenmirror.PhoneFrameEnvelopeWriter
import com.clindsay94.remex.screenmirror.PhoneScreenInbound
import com.clindsay94.remex.screenmirror.PhoneScreenWire
import com.clindsay94.remex.screenmirror.QueuedInput
import com.clindsay94.remex.screenmirror.coalesceQueued
import com.clindsay94.remex.screenmirror.isStaleAt
import com.clindsay94.remex.screenmirror.mirrorStreamConfig
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch

/** What the service needs to know about the session the controller is starting (B-T5 supplies it). */
internal data class ScreenMirrorPlan(
    val target: ChannelTarget,
    val pcName: String,
    val limits: MirrorLimits,
    val pickOneApp: Boolean,
)

/** The service's way back to `ScreenMirrorController`; set once per process by the binding (B-T5). */
internal interface ScreenMirrorHost {
    fun plan(sessionId: String): ScreenMirrorPlan?

    fun onCaptureStarted(sessionId: String, config: MirrorStreamConfig)

    /** The system ended the projection (the status-bar chip, or anything else). */
    fun onProjectionStopped(sessionId: String)

    fun onUplinkClosed(sessionId: String)

    /** The notification's Stop. */
    fun onUserStop(sessionId: String)

    /** Encoder failure or no usable encoder. */
    fun onCaptureFailed(sessionId: String)

    /** What `phone_screen_meta` reports for [sessionId] right now. */
    fun capabilities(sessionId: String): MirrorCapabilities

    /** One PC input through the control gate; null when it was performed. */
    suspend fun onControlInput(input: PhoneScreenInbound.Input, session: ControlSession): ControlRefusal?
}

/**
 * The mediaProjection foreground service behind a screen share (spec §4, plan B-T4): projection,
 * encoder, uplink, keep-screen-on. Holds no session policy; every stop goes through
 * `ScreenMirrorController.stop`, which ends here in [halt]. Teardown is idempotent.
 */
class ScreenMirrorService : Service() {
    companion object {
        private const val TAG = "ScreenMirrorService"
        private const val CHANNEL_ID = ScreenMirrorNotifications.CHANNEL_ID
        private const val NOTIFICATION_ID = 1201

        const val ACTION_START = "com.clindsay94.remex.screenmirror.START"
        const val ACTION_STOP = "com.clindsay94.remex.screenmirror.STOP"
        private const val EXTRA_RESULT_CODE = "resultCode"
        private const val EXTRA_DATA = "data"
        private const val EXTRA_SESSION_ID = "sessionId"
        private const val EXTRA_TOKEN = "token"

        @Volatile internal var host: ScreenMirrorHost? = null

        @Volatile private var live: ScreenMirrorService? = null

        /** Starts capture with the projection grant from Android's dialog. */
        fun start(context: Context, resultCode: Int, data: Intent, sessionId: String, token: String) {
            val intent =
                Intent(context, ScreenMirrorService::class.java)
                    .setAction(ACTION_START)
                    .putExtra(EXTRA_RESULT_CODE, resultCode)
                    .putExtra(EXTRA_DATA, data)
                    .putExtra(EXTRA_SESSION_ID, sessionId)
                    .putExtra(EXTRA_TOKEN, token)
            context.startForegroundService(intent)
        }

        /** Tears the running share down without reporting it; the controller already knows. */
        fun halt() {
            live?.let { service -> service.mainHandler.post { service.teardown() } }
        }

        fun requestKeyframe() {
            live?.encoder?.requestKeyframe()
        }

        fun tune(fps: Int, bitrateKbps: Int) {
            live?.encoder?.tune(fps, bitrateKbps)
        }

        /** Steps to [to] when it is lower than the running preset; otherwise nothing changes. */
        fun stepDown(to: MirrorPreset) {
            live?.let { s -> s.encoderHandler?.post { s.stepDownTo(to) } }
        }

        /** For the overflow rule in the binding (spec §5: three in 5 s step down one preset). */
        fun overflowsInLast5s(): Int = live?.queue?.overflowsInLast5s() ?: 0

        fun currentPreset(): MirrorPreset? = live?.config?.preset

        /** Sends meta again with the controller's current capabilities (the switch or the service changed). */
        fun resendMeta() {
            live?.let { s ->
                s.encoderHandler?.post {
                    val id = s.sessionId
                    val c = s.config
                    if (id != null && c != null && !s.tornDown.get()) s.sendMeta(id, c)
                }
            }
        }

        /** The screen a whole-screen share captures, which is where PC input lands. */
        fun displaySize(): Pair<Int, Int>? = live?.displaySize()

        // Inputs waiting for the consumer; one gesture runs at a time, so a burst queues here and is coalesced.
        private const val INPUT_QUEUE = 64
    }

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    // Main: the control service's input-method state is written there. Cancelled at teardown, so nothing is
    // performed after the share stops, even mid-hold or mid-gesture.
    private val inputScope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val inputs = Channel<QueuedInput>(Channel.UNLIMITED)
    private val inputAdmission = InputAdmission(INPUT_QUEUE)
    private val mainHandler by lazy { Handler(mainLooper) }
    private val tornDown = AtomicBoolean(false)

    private var encoderThread: HandlerThread? = null
    @Volatile private var encoderHandler: Handler? = null
    private var projection: MediaProjection? = null
    @Volatile private var encoder: ScreenMirrorEncoder? = null
    @Volatile private var choice: AvcEncoderChoice? = null
    @Volatile private var uplink: PhoneScreenUplink? = null
    private var wakeLock: PowerManager.WakeLock? = null
    @Volatile private var queue: MirrorFrameQueue? = null

    @Volatile private var sessionId: String? = null
    private var plan: ScreenMirrorPlan? = null
    private var defaultPreset = MirrorPreset.BALANCED
    private var keepScreenOn = true

    // Encoder-thread state.
    @Volatile private var config: MirrorStreamConfig? = null
    private var sourceWidth = 0
    private var sourceHeight = 0
    @Volatile private var streamSerial = 0L
    private var notifiedControl = false

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_STOP -> {
                sessionId?.let { host?.onUserStop(it) }
                teardown()
            }
            ACTION_START -> begin(intent)
            // A null-intent restart after process death has no grant to resume with.
            else -> stopSelf()
        }
        return START_NOT_STICKY
    }

    override fun onConfigurationChanged(newConfig: Configuration) {
        super.onConfigurationChanged(newConfig)
        val (w, h) = displaySize()
        encoderHandler?.post { onSourceResized(w, h) }
    }

    override fun onDestroy() {
        teardown()
        scope.cancel()
        super.onDestroy()
    }

    private fun begin(intent: Intent) {
        val id = intent.getStringExtra(EXTRA_SESSION_ID)
        val token = intent.getStringExtra(EXTRA_TOKEN)
        val resultCode = intent.getIntExtra(EXTRA_RESULT_CODE, 0)
        val data = intent.getParcelableExtra(EXTRA_DATA, Intent::class.java)
        val callbacks = host
        val sessionPlan = id?.let { callbacks?.plan(it) }
        if (live != null || id == null || token.isNullOrBlank() || data == null || callbacks == null || sessionPlan == null) {
            Log.w(TAG, "Refusing a screen share start with no matching session")
            if (live == null) {
                // startForegroundService still requires startForeground before stopping.
                try {
                    createNotificationChannel()
                    startForeground(NOTIFICATION_ID, buildNotification(""), ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION)
                } catch (e: Exception) {
                    Log.w(TAG, "Foreground start for the refused share failed", e)
                }
                stopForeground(STOP_FOREGROUND_REMOVE)
                stopSelf()
            }
            return
        }

        // Foreground with the mediaProjection type BEFORE getMediaProjection (Android 14).
        createNotificationChannel()
        try {
            startForeground(NOTIFICATION_ID, buildNotification(sessionPlan.pcName), ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION)
        } catch (e: Exception) {
            Log.e(TAG, "Screen share foreground start failed", e)
            callbacks.onCaptureFailed(id)
            stopSelf()
            return
        }
        live = this
        sessionId = id
        plan = sessionPlan

        val manager = getSystemService(MediaProjectionManager::class.java)
        val granted =
            try {
                manager?.getMediaProjection(resultCode, data)
            } catch (e: Exception) {
                Log.e(TAG, "getMediaProjection failed", e)
                null
            }
        val encoderChoice = pickAvcEncoder()
        if (granted == null || encoderChoice == null) {
            granted?.stop()
            callbacks.onCaptureFailed(id)
            teardown()
            return
        }
        projection = granted
        choice = encoderChoice

        val thread = HandlerThread("ScreenMirrorEncoder", Process.THREAD_PRIORITY_URGENT_DISPLAY).also { it.start() }
        encoderThread = thread
        val handler = Handler(thread.looper)
        encoderHandler = handler
        // Registered before createVirtualDisplay (required from Android 14).
        granted.registerCallback(ProjectionCallback(id), handler)
        inputScope.launch { consumeInputs(id) }

        scope.launch {
            val settings = SettingsManager(applicationContext)
            defaultPreset = settings.screenDefaultPresetFlow.first()
            keepScreenOn = settings.screenKeepOnFlow.first()

            val link = PhoneScreenUplink()
            link.onText = { inbound -> onUplinkText(id, inbound) }
            link.onClosed = { if (!tornDown.get()) host?.onUplinkClosed(id) }
            uplink = link
            if (!link.connect(applicationContext, sessionPlan.target, token)) {
                if (!tornDown.get()) host?.onUplinkClosed(id)
                return@launch
            }
            if (tornDown.get()) {
                link.close()
                return@launch
            }
            handler.post { startEncoding(id, granted, encoderChoice, handler) }
        }
    }

    private fun startEncoding(id: String, granted: MediaProjection, encoderChoice: AvcEncoderChoice, handler: Handler) {
        if (tornDown.get()) return
        if (sourceWidth <= 0 || sourceHeight <= 0) {
            val (w, h) = displaySize()
            sourceWidth = w
            sourceHeight = h
        }
        val first = configFor(defaultPreset)
        val frames = MirrorFrameQueue(clock = { android.os.SystemClock.elapsedRealtime() })
        queue = frames
        val mirrorEncoder =
            ScreenMirrorEncoder(
                projection = granted,
                choice = encoderChoice,
                densityDpi = resources.displayMetrics.densityDpi,
                handler = handler,
                onAccessUnit = { au, keyFrame, sequence -> onAccessUnit(frames, au, keyFrame, sequence) },
                onFailure = { if (!tornDown.get()) host?.onCaptureFailed(id) },
            )
        encoder = mirrorEncoder
        streamSerial = 1
        config = first
        sendMeta(id, first)
        mirrorEncoder.start(first)
        mainHandler.post { acquireWakeLock() }
        host?.onCaptureStarted(id, first)
    }

    private fun onAccessUnit(frames: MirrorFrameQueue, au: ByteArray, keyFrame: Boolean, sequence: Long) {
        val wrapped = PhoneFrameEnvelopeWriter.wrap(au, streamSerial, sequence, keyFrame)
        if (frames.offer(wrapped, keyFrame) == MirrorFrameQueue.OfferResult.NeedKeyframe) encoder?.requestKeyframe()
        uplink?.pump(frames)
    }

    private fun onUplinkText(id: String, inbound: PhoneScreenInbound) {
        when (inbound) {
            is PhoneScreenInbound.Keyframe -> if (inbound.sessionId == id) encoder?.requestKeyframe()
            is PhoneScreenInbound.Tune -> if (inbound.sessionId == id) encoder?.tune(inbound.fps, inbound.bitrateKbps)
            // OkHttp's reader thread: queue only. A full queue drops the new input, lifts aside, as the PC's does.
            is PhoneScreenInbound.Input ->
                if (inputAdmission.admit(inbound)) inputs.trySend(QueuedInput(inbound, android.os.SystemClock.uptimeMillis()))
            else -> Unit
        }
    }

    private suspend fun consumeInputs(id: String) {
        for (first in inputs) {
            val batch = mutableListOf(first)
            while (true) batch += inputs.tryReceive().getOrNull() ?: break
            for (queued in batch) inputAdmission.taken(queued.input)
            for (queued in coalesceQueued(batch)) {
                val input = queued.input
                if (queued.isStaleAt(android.os.SystemClock.uptimeMillis())) {
                    Log.d(TAG, "PC input ${input.kind.wire} dropped: stale")
                    continue
                }
                val session = ControlSession(id, CapturedScope.of(plan?.pickOneApp ?: false), streamSerial)
                val h = host
                val refusal = if (h == null) ControlRefusal.WRONG_SESSION else h.onControlInput(input, session)
                if (refusal != null) Log.d(TAG, "PC input ${input.kind.wire} dropped: $refusal")
            }
        }
    }

    // Encoder thread.
    private fun stepDownTo(to: MirrorPreset) {
        val current = config ?: return
        if (to.ordinal <= current.preset.ordinal) return
        reconfigure(configFor(to))
    }

    // Encoder thread.
    private fun onSourceResized(width: Int, height: Int) {
        if (width <= 0 || height <= 0 || (width == sourceWidth && height == sourceHeight)) return
        sourceWidth = width
        sourceHeight = height
        // Before the first frame this only records the captured content's size (one-app capture).
        val current = config ?: return
        reconfigure(configFor(current.preset))
    }

    /** Rotation, step-down and resize: serial +1, meta, then the encoder at the new size on an IDR. */
    private fun reconfigure(next: MirrorStreamConfig) {
        val id = sessionId ?: return
        if (tornDown.get()) return
        streamSerial++
        // The PC's held touch was aimed at the old picture.
        inputScope.launch { RemexControlService.releaseTouch() }
        config = next
        queue?.clear()
        sendMeta(id, next)
        encoder?.reconfigure(next)
        host?.onCaptureStarted(id, next)
    }

    private fun configFor(preset: MirrorPreset): MirrorStreamConfig {
        val limits = plan?.limits ?: MirrorLimits(0, 0, 0)
        return mirrorStreamConfig(
            displayW = sourceWidth,
            displayH = sourceHeight,
            phoneDefault = preset,
            maxLongEdge = limits.maxLongEdge,
            maxFps = limits.maxFps,
            maxBitrateKbps = limits.maxBitrateKbps,
            softwareEncoder = choice?.software ?: false,
        )
    }

    private fun sendMeta(id: String, c: MirrorStreamConfig) {
        val capabilities = host?.capabilities(id) ?: MirrorCapabilities.NONE
        val meta =
            PhoneScreenWire.metaJson(
                sessionId = id,
                streamSerial = streamSerial,
                width = c.width,
                height = c.height,
                rotation = displayRotationDegrees(),
                fps = c.fps,
                bitrateKbps = c.bitrateKbps,
                encoderName = choice?.name.orEmpty(),
                capturedScope = CapturedScope.of(plan?.pickOneApp ?: false),
                capabilities = capabilities,
            )
        if (uplink?.sendMeta(meta) != true) Log.w(TAG, "Could not send phone_screen_meta (serial $streamSerial)")
        showControlInNotification(capabilities.control)
    }

    // Meta is re-sent on every capability change, so the title follows what the PC was last told. Posted to main,
    // where teardown runs, so a late post cannot outlive stopForeground as an orphan notification.
    private fun showControlInNotification(control: Boolean) {
        mainHandler.post {
            if (tornDown.get()) return@post
            if (control == notifiedControl) return@post
            notifiedControl = control
            getSystemService(NotificationManager::class.java)
                ?.notify(NOTIFICATION_ID, buildNotification(plan?.pcName.orEmpty(), control))
        }
    }

    private fun displaySize(): Pair<Int, Int> {
        val bounds = getSystemService(WindowManager::class.java).maximumWindowMetrics.bounds
        return bounds.width() to bounds.height()
    }

    private fun displayRotationDegrees(): Int =
        (getSystemService(DisplayManager::class.java)?.getDisplay(Display.DEFAULT_DISPLAY)?.rotation ?: 0) * 90

    // SCREEN_DIM_WAKE_LOCK is the contract's choice: the phone may dim, not sleep. No timeout: a share
    // has no fixed length, and teardown (every stop path, and onDestroy) releases it.
    @Suppress("DEPRECATION")
    @SuppressLint("WakelockTimeout")
    private fun acquireWakeLock() {
        if (!keepScreenOn || tornDown.get() || wakeLock != null) return
        val power = getSystemService(PowerManager::class.java) ?: return
        wakeLock = power.newWakeLock(PowerManager.SCREEN_DIM_WAKE_LOCK, "RemEx:ScreenShare").also { it.acquire() }
    }

    private fun releaseWakeLock() {
        wakeLock?.let { if (it.isHeld) it.release() }
        wakeLock = null
    }

    /** Idempotent; marks itself torn down first so our own projection stop is not reported as the system's. */
    private fun teardown() {
        if (!tornDown.compareAndSet(false, true)) return
        live = null
        inputScope.cancel()
        inputs.close()
        RemexControlService.releaseTouch()
        releaseWakeLock()
        uplink?.close()
        uplink = null
        encoder?.release()
        encoder = null
        val ended = projection
        projection = null
        val thread = encoderThread
        val handler = encoderHandler
        encoderThread = null
        encoderHandler = null
        if (handler != null) {
            // After the encoder's own release, which is queued on the same thread.
            handler.post {
                try {
                    ended?.stop()
                } catch (e: Exception) {
                    Log.w(TAG, "MediaProjection stop failed", e)
                }
                thread?.quitSafely()
            }
        } else {
            ended?.stop()
        }
        stopForeground(STOP_FOREGROUND_REMOVE)
        stopSelf()
    }

    private inner class ProjectionCallback(private val id: String) : MediaProjection.Callback() {
        override fun onStop() {
            if (tornDown.get()) return
            host?.onProjectionStopped(id)
            mainHandler.post { teardown() }
        }

        override fun onCapturedContentResize(width: Int, height: Int) {
            onSourceResized(width, height)
        }

        override fun onCapturedContentVisibilityChanged(isVisible: Boolean) {
            encoder?.setPaused(!isVisible)
        }
    }

    private fun createNotificationChannel() = ScreenMirrorNotifications.ensureChannel(this)

    private fun buildNotification(pcName: String, control: Boolean = false): Notification {
        val title =
            if (control) getString(R.string.screen_share_control_notification_title)
            else getString(R.string.screen_share_active_notification_title, pcName)
        val open =
            PendingIntent.getActivity(
                this,
                0,
                Intent(this, MainActivity::class.java).apply { flags = Intent.FLAG_ACTIVITY_SINGLE_TOP },
                PendingIntent.FLAG_IMMUTABLE,
            )
        val stop =
            PendingIntent.getService(
                this,
                0,
                Intent(this, ScreenMirrorService::class.java).setAction(ACTION_STOP),
                PendingIntent.FLAG_IMMUTABLE,
            )
        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(title)
            .setOngoing(true)
            .setSilent(true)
            .setOnlyAlertOnce(true)
            .setContentIntent(open)
            .addAction(0, getString(R.string.screen_share_stop), stop)
            .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
            .build()
    }
}
