package com.clindsay94.remex.ui.screens

import android.os.SystemClock
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.stringResource
import com.clindsay94.remex.R
import kotlinx.coroutines.delay

/** Whole seconds left until [deadlineElapsedMs], re-read once a second until it reaches 0. */
@Composable
fun rememberPairingBlockRemainingSeconds(deadlineElapsedMs: Long): Int {
    var now by remember(deadlineElapsedMs) { mutableLongStateOf(SystemClock.elapsedRealtime()) }

    LaunchedEffect(deadlineElapsedMs) {
        while (PairingBlock.remainingSeconds(deadlineElapsedMs, now) > 0) {
            delay(1000)
            now = SystemClock.elapsedRealtime()
        }
    }
    return PairingBlock.remainingSeconds(deadlineElapsedMs, now)
}

/** One line under a block error: the wait left, then that the user may try again. It starts nothing. */
@Composable
fun PairingBlockCountdown(
        deadlineElapsedMs: Long,
        modifier: Modifier = Modifier,
        color: Color = MaterialTheme.colorScheme.onSurfaceVariant,
) {
    val remaining = rememberPairingBlockRemainingSeconds(deadlineElapsedMs)

    Text(
            text =
                    if (remaining > 0) stringResource(R.string.pairing_block_countdown, PairingBlock.format(remaining))
                    else stringResource(R.string.pairing_block_ready),
            style = MaterialTheme.typography.bodyMedium,
            color = color,
            modifier = modifier,
    )
}
