package com.clindsay94.remex.service

import android.app.KeyguardManager
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.BatteryManager
import android.os.PowerManager
import android.util.Log
import com.clindsay94.remex.ConnectionActivity
import com.clindsay94.remex.screenmirror.MirrorCall
import com.clindsay94.remex.screenmirror.MirrorCapture
import com.clindsay94.remex.screenmirror.MirrorSignalMapping
import com.clindsay94.remex.screenmirror.MirrorState
import com.clindsay94.remex.screenmirror.ScreenMirrorController
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch

/**
 * The phone's real stop triggers (plan B-T5): screen off, thermal status, the battery sticky intent,
 * the control connection dropping, and the uplink queue overflowing. Every call runs on [scope], the
 * controller's single thread.
 */
internal class ScreenMirrorSignals(
    private val context: Context,
    private val controller: ScreenMirrorController,
    private val capture: MirrorCapture,
    private val scope: CoroutineScope,
) {
    private var receiver: BroadcastReceiver? = null

    fun start(isConnected: StateFlow<Boolean>) {
        // Always on, not only during a share: a request is refused at CRITICAL, so the controller
        // has to know the status before one arrives.
        context.getSystemService(PowerManager::class.java)?.let { power ->
            dispatch(MirrorSignalMapping.thermal(power.currentThermalStatus))
            power.addThermalStatusListener(context.mainExecutor) { status -> dispatch(MirrorSignalMapping.thermal(status)) }
        }
        scope.launch { isConnected.collect { connected -> apply(MirrorSignalMapping.connection(connected)) } }
        scope.launch {
            controller.state.map { it !is MirrorState.Idle }.distinctUntilChanged().collect { active ->
                if (active) arm() else disarm()
            }
        }
        scope.launch {
            controller.state.map { it is MirrorState.Live }.distinctUntilChanged().collectLatest { live ->
                if (live) pollOverflows()
            }
        }
        scope.launch {
            controller.state.map { it !is MirrorState.Idle }.distinctUntilChanged().collectLatest { active ->
                if (active) pollKeyguard()
            }
        }
    }

    private suspend fun pollKeyguard() {
        val keyguard = context.getSystemService(KeyguardManager::class.java) ?: return
        while (true) {
            delay(KEYGUARD_POLL_MS)
            apply(MirrorSignalMapping.keyguard(keyguard.isKeyguardLocked))
        }
    }

    private suspend fun pollOverflows() {
        while (true) {
            delay(OVERFLOW_POLL_MS)
            val call = MirrorSignalMapping.overflows(ScreenMirrorService.overflowsInLast5s(), ScreenMirrorService.currentPreset())
            if (call != null) {
                apply(call)
                // The overflows that caused this step stay in the 5 s window; let them age out.
                delay(OVERFLOW_WINDOW_MS)
            }
        }
    }

    private fun arm() {
        // A live share is use of the connection: the idle teardown must not close /ws under it.
        ConnectionActivity.hold(HOLD_REASON)
        if (receiver != null) return
        val r =
            object : BroadcastReceiver() {
                override fun onReceive(c: Context?, intent: Intent?) {
                    when (intent?.action) {
                        Intent.ACTION_SCREEN_OFF -> dispatch(MirrorCall.LockedOrScreenOff)
                        Intent.ACTION_BATTERY_CHANGED -> dispatch(batteryFrom(intent))
                    }
                }
            }
        try {
            context.registerReceiver(
                r,
                IntentFilter().apply {
                    addAction(Intent.ACTION_SCREEN_OFF)
                    addAction(Intent.ACTION_BATTERY_CHANGED)
                },
                Context.RECEIVER_NOT_EXPORTED,
            )
            receiver = r
        } catch (e: RuntimeException) {
            Log.w(TAG, "Could not register the screen share signals", e)
        }
    }

    private fun disarm() {
        ConnectionActivity.release(HOLD_REASON)
        val r = receiver ?: return
        receiver = null
        runCatching { context.unregisterReceiver(r) }
    }

    private fun dispatch(call: MirrorCall?) {
        if (call != null) scope.launch { apply(call) }
    }

    private fun apply(call: MirrorCall?) {
        if (call != null) MirrorSignalMapping.apply(call, controller, capture)
    }

    companion object {
        private const val TAG = "ScreenMirrorSignals"
        private const val HOLD_REASON = "screen_share"
        private const val OVERFLOW_POLL_MS = 1_000L
        private const val OVERFLOW_WINDOW_MS = 5_000L
        private const val KEYGUARD_POLL_MS = 1_000L

        fun batteryFrom(intent: Intent): MirrorCall.Battery? =
            MirrorSignalMapping.battery(
                level = intent.getIntExtra(BatteryManager.EXTRA_LEVEL, -1),
                scale = intent.getIntExtra(BatteryManager.EXTRA_SCALE, -1),
                status = intent.getIntExtra(BatteryManager.EXTRA_STATUS, -1),
                plugged = intent.getIntExtra(BatteryManager.EXTRA_PLUGGED, 0),
            )
    }
}
