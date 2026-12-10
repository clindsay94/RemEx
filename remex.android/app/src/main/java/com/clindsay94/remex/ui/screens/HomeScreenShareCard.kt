package com.clindsay94.remex.ui.screens

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Cast
import androidx.compose.material.icons.filled.Stop
import androidx.compose.material3.ExperimentalMaterial3ExpressiveApi
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.clindsay94.remex.R
import com.clindsay94.remex.ui.components.RemexHapticEvent
import com.clindsay94.remex.ui.components.rememberRemexHaptics
import com.clindsay94.remex.ui.theme.rememberRemexButtonShapes

/** The PC card's screen share row (plan B-T7): the offer button, or "Sharing screen" with Stop. */
@OptIn(ExperimentalMaterial3ExpressiveApi::class)
@Composable
internal fun HomeScreenShareSection(share: HomeScreenShare, onShare: () -> Unit, onStop: () -> Unit) {
    if (share.mode == HomeScreenShareMode.HIDDEN) return
    val haptics = rememberRemexHaptics()
    val buttonShapes = rememberRemexButtonShapes()

    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        if (share.mode == HomeScreenShareMode.SHARING) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Icon(
                    Icons.Default.Cast,
                    contentDescription = null,
                    tint = MaterialTheme.colorScheme.primary,
                    modifier = Modifier.size(18.dp),
                )
                Spacer(Modifier.width(8.dp))
                Text(
                    stringResource(R.string.home_pc_sharing_screen),
                    style = MaterialTheme.typography.titleSmall,
                    color = MaterialTheme.colorScheme.primary,
                    modifier = Modifier.weight(1f),
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                OutlinedButton(
                    onClick = {
                        haptics.perform(RemexHapticEvent.Press)
                        onStop()
                    },
                    shapes = buttonShapes,
                ) {
                    Icon(Icons.Default.Stop, contentDescription = null, modifier = Modifier.size(18.dp))
                    Spacer(Modifier.width(8.dp))
                    Text(stringResource(R.string.screen_share_stop))
                }
            }
        } else {
            FilledTonalButton(
                onClick = {
                    haptics.perform(RemexHapticEvent.Press)
                    onShare()
                },
                enabled = share.mode == HomeScreenShareMode.OFFER,
                shapes = buttonShapes,
                modifier = Modifier.fillMaxWidth(),
            ) {
                Icon(Icons.Default.Cast, contentDescription = null, modifier = Modifier.size(18.dp))
                Spacer(Modifier.width(8.dp))
                Text(stringResource(R.string.home_pc_share_screen), maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
        }
        share.ended?.let { ended ->
            Text(
                stringResource(
                    when (ended) {
                        ScreenShareEnded.LOCKED -> R.string.screen_share_ended_locked
                        ScreenShareEnded.BATTERY -> R.string.screen_share_ended_battery
                        ScreenShareEnded.HOT -> R.string.screen_share_ended_hot
                        ScreenShareEnded.DISCONNECTED -> R.string.screen_share_ended_disconnected
                    },
                ),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}
