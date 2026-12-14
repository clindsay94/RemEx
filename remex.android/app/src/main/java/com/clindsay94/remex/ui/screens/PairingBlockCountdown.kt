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
import androidx.compose.ui.res.stringResource
import com.clindsay94.remex.R
import kotlinx.coroutines.delay

/** One line under a block error: the wait left, then that the user may try again. It starts nothing. */
@Composable
fun PairingBlockCountdown(deadlineElapsedMs: Long, modifier: Modifier = Modifier) {
    var now by remember(deadlineElapsedMs) { mutableLongStateOf(SystemClock.elapsedRealtime()) }
    val remaining = PairingBlock.remainingSeconds(deadlineElapsedMs, now)

    LaunchedEffect(deadlineElapsedMs) {
        while (PairingBlock.remainingSeconds(deadlineElapsedMs, now) > 0) {
            delay(1000)
            now = SystemClock.elapsedRealtime()
        }
    }

    Text(
            text =
                    if (remaining > 0) stringResource(R.string.pairing_block_countdown, PairingBlock.format(remaining))
                    else stringResource(R.string.pairing_block_ready),
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            modifier = modifier,
    )
}
