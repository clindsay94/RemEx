package com.clindsay94.remex.screenmirror

/** The controller or capture call one phone signal (lock, thermal, battery, connection, overflow) turns into. */
sealed interface MirrorCall {
    data object LockedOrScreenOff : MirrorCall

    data class Thermal(val status: Int) : MirrorCall

    data class Battery(val percent: Int, val charging: Boolean) : MirrorCall

    data object ControlDisconnected : MirrorCall

    data class StepDown(val to: MirrorPreset) : MirrorCall
}

/** Android's raw signal values to [MirrorCall]s (plan B-T5); `service/ScreenMirrorSignals` feeds it. */
object MirrorSignalMapping {
    /** Spec §5: three queue overflows in 5 s step the stream down one preset. */
    const val OVERFLOWS_TO_STEP_DOWN = 3

    // android.os.BatteryManager.BATTERY_STATUS_CHARGING and _FULL, copied so this package stays pure.
    private const val BATTERY_STATUS_CHARGING = 2
    private const val BATTERY_STATUS_FULL = 5

    fun thermal(status: Int): MirrorCall? =
        if (status in MirrorThermal.NONE..MirrorThermal.SHUTDOWN) MirrorCall.Thermal(status) else null

    /** From `ACTION_BATTERY_CHANGED`'s level, scale, status and plugged extras; null when unreadable. */
    fun battery(level: Int, scale: Int, status: Int, plugged: Int): MirrorCall.Battery? {
        if (level < 0 || scale <= 0) return null
        val percent = (level * 100 / scale).coerceIn(0, 100)
        val charging = plugged != 0 || status == BATTERY_STATUS_CHARGING || status == BATTERY_STATUS_FULL
        return MirrorCall.Battery(percent, charging)
    }

    fun connection(connected: Boolean): MirrorCall? = if (connected) null else MirrorCall.ControlDisconnected

    /** Polled, because a lock that leaves the screen on (Lockdown, a remote lock) sends no SCREEN_OFF. */
    fun keyguard(locked: Boolean): MirrorCall? = if (locked) MirrorCall.LockedOrScreenOff else null

    fun overflows(count: Int, current: MirrorPreset?): MirrorCall? {
        if (count < OVERFLOWS_TO_STEP_DOWN) return null
        return current?.stepDown()?.let { MirrorCall.StepDown(it) }
    }

    fun apply(call: MirrorCall, controller: ScreenMirrorController, capture: MirrorCapture) {
        when (call) {
            MirrorCall.LockedOrScreenOff -> controller.onLockedOrScreenOff()
            is MirrorCall.Thermal -> controller.onThermal(call.status)
            is MirrorCall.Battery -> controller.onBattery(call.percent, call.charging)
            MirrorCall.ControlDisconnected -> controller.onControlDisconnected()
            is MirrorCall.StepDown -> capture.stepDown(call.to)
        }
    }
}
