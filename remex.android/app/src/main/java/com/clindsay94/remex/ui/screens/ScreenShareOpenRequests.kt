package com.clindsay94.remex.ui.screens

import android.content.Intent
import android.util.Log
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/**
 * The screen share request notification's tap (RemEx-lycq5). It carries the requestId only, and
 * [consume] honours it only when it equals the request the controller is waiting on: MainActivity
 * is exported, so any app can start it with this extra (the RoutineOpenRequests hardening).
 */
object ScreenShareOpenRequests {
    const val EXTRA_REQUEST_ID = "com.clindsay94.remex.screenshare.OPEN_REQUEST_ID"
    private const val ID_MAX = 128

    private val _pending = MutableStateFlow<String?>(null)
    val pending: StateFlow<String?> = _pending.asStateFlow()

    fun offer(intent: Intent?): Boolean {
        if (intent == null) return false
        val requestId =
            try {
                // Reading any extra unparcels the whole bundle, which can throw on a hostile intent.
                intent.getStringExtra(EXTRA_REQUEST_ID)?.also { intent.removeExtra(EXTRA_REQUEST_ID) }
            } catch (e: RuntimeException) {
                Log.w("ScreenShareOpenRequests", "Ignoring an intent whose extras could not be read.", e)
                null
            } ?: return false
        return offerRequestId(requestId)
    }

    fun offerRequestId(requestId: String?): Boolean {
        if (requestId.isNullOrBlank() || requestId.length > ID_MAX) return false
        _pending.value = requestId
        return true
    }

    /** Takes the pending request either way; returns it only when it is [pendingRequestId]. */
    fun consume(pendingRequestId: String?): String? {
        val requested = _pending.value
        _pending.value = null
        return requested?.takeIf { pendingRequestId != null && it == pendingRequestId }
    }
}
