package com.clindsay94.remex.ui.screens

import java.util.Locale

/**
 * The wrong-PIN pause the PC reports as `ERROR: PAIR_BLOCKED: <seconds>` (RemEx-ctcxv.27). Deadlines are
 * on `SystemClock.elapsedRealtime()`, so a clock change cannot shorten or stretch the wait.
 */
internal object PairingBlock {
    private const val MAX_SECONDS = 900

    /** The seconds the PC gave, or null when [failure] is not a block or its detail is not 1 to 900. */
    fun secondsFrom(failure: PairingFailure): Int? {
        if (failure.code != "PAIR_BLOCKED") return null
        val seconds = failure.detail.trim().toIntOrNull() ?: return null
        return seconds.takeIf { it in 1..MAX_SECONDS }
    }

    fun deadline(nowElapsedMs: Long, seconds: Int): Long = nowElapsedMs + seconds * 1000L

    /** Whole seconds left, rounded up; 0 once the deadline is reached. */
    fun remainingSeconds(deadlineElapsedMs: Long, nowElapsedMs: Long): Int {
        val leftMs = deadlineElapsedMs - nowElapsedMs
        if (leftMs <= 0) return 0
        return ((leftMs + 999) / 1000).toInt()
    }

    fun format(seconds: Int): String = String.format(Locale.ROOT, "%d:%02d", seconds / 60, seconds % 60)

    // Try again stays usable during the wait, so a user who opened pairing on the PC can go on at once.
    fun mayTryAgain(remainingSeconds: Int): Boolean = true
}
