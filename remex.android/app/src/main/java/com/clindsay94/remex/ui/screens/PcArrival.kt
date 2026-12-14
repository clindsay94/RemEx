package com.clindsay94.remex.ui.screens

/**
 * Decides when the PC "arrived" (live link C, RemEx-d1od5): a connect after at least
 * [MIN_ABSENCE_MS] disconnected. Decided on the phone from its own connection state; nothing is
 * sent by the PC for it.
 *
 * The first connect of a process never counts, so opening the app is not an arrival. A host switch
 * drives disconnect-then-connect within a moment, which is far short of the absence and stays quiet.
 * Repeating the current state changes nothing. [nowMs] must be a monotonic clock that keeps counting
 * while the phone sleeps (`SystemClock.elapsedRealtime`).
 */
class PcArrivalTracker(private val nowMs: () -> Long) {
    private var connected = false
    private var everConnected = false
    private var disconnectedAtMs: Long? = null

    /** Records the new connection state; true when this connect is an arrival. */
    fun onConnectionChanged(connected: Boolean): Boolean {
        if (connected == this.connected) return false
        this.connected = connected
        val now = nowMs()
        if (!connected) {
            disconnectedAtMs = now
            return false
        }
        val firstConnect = !everConnected
        everConnected = true
        val since = disconnectedAtMs ?: return false
        return !firstConnect && now - since >= MIN_ABSENCE_MS
    }

    companion object {
        /** How long the PC has to have been gone before coming back counts as arriving. */
        const val MIN_ABSENCE_MS: Long = 10 * 60 * 1000L
    }
}
