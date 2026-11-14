package com.clindsay94.remex.ui.screens

import androidx.compose.runtime.Composable
import androidx.lifecycle.compose.LifecycleStartEffect
import com.clindsay94.remex.DesktopPeekDemand

/**
 * Holds the [DesktopPeekDemand] lease named [key] while [active] and this composable is started, the
 * same way [TelemetryLeaseEffect] does (RemEx-xxz5f). [active] is the pager's "this page is settled and
 * on screen", so a page half-swiped past does not ask the PC for pictures.
 */
@Composable
internal fun DesktopPeekLeaseEffect(key: String, active: Boolean) {
    LifecycleStartEffect(key, active) {
        if (active) DesktopPeekDemand.leases.acquire(key) else DesktopPeekDemand.leases.release(key)
        onStopOrDispose { DesktopPeekDemand.leases.release(key) }
    }
}
