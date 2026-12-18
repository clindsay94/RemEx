package com.clindsay94.remex.ui.screens

import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.provider.Settings
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3ExpressiveApi
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.clindsay94.remex.R
import com.clindsay94.remex.ui.components.RemexHapticEvent
import com.clindsay94.remex.ui.components.rememberRemexHaptics
import com.clindsay94.remex.ui.theme.rememberRemexButtonShapes

/**
 * Play's prominent disclosure for the accessibility service: its own full screen, shown on every turn-on until the
 * person agrees once, and always before control is on or Accessibility settings open. Nothing happens until they tap
 * Agree; Back or No thanks is a decline, which turns control off and records no consent.
 */
@OptIn(ExperimentalMaterial3ExpressiveApi::class)
@Composable
internal fun ControlDisclosureScreen(opensSettings: Boolean, onAgree: () -> Unit, onDecline: () -> Unit) {
    val haptics = rememberRemexHaptics()
    Dialog(
        onDismissRequest = onDecline,
        properties = DialogProperties(usePlatformDefaultWidth = false, dismissOnClickOutside = false),
    ) {
        Surface(modifier = Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.surface) {
            Column(
                modifier = Modifier.fillMaxSize().safeDrawingPadding().padding(24.dp),
                verticalArrangement = Arrangement.spacedBy(16.dp),
            ) {
                Column(
                    modifier = Modifier.weight(1f).verticalScroll(rememberScrollState()),
                    verticalArrangement = Arrangement.spacedBy(16.dp),
                ) {
                    Text(
                        stringResource(R.string.screen_control_disclosure_title),
                        style = MaterialTheme.typography.headlineSmall,
                        modifier = Modifier.semantics { heading() },
                    )
                    for (paragraph in DISCLOSURE_PARAGRAPHS) {
                        Text(stringResource(paragraph), style = MaterialTheme.typography.bodyLarge)
                    }
                    if (opensSettings) Text(stringResource(R.string.screen_control_disclosure_settings_next), style = MaterialTheme.typography.bodyLarge)
                }
                Button(
                    onClick = {
                        haptics.perform(RemexHapticEvent.Press)
                        onAgree()
                    },
                    shapes = rememberRemexButtonShapes(),
                    modifier = Modifier.fillMaxWidth(),
                ) { Text(stringResource(R.string.screen_control_disclosure_accept)) }
                OutlinedButton(
                    onClick = {
                        haptics.perform(RemexHapticEvent.Press)
                        onDecline()
                    },
                    shapes = rememberRemexButtonShapes(),
                    modifier = Modifier.fillMaxWidth(),
                ) { Text(stringResource(R.string.screen_control_disclosure_decline)) }
            }
        }
    }
}

/** Only after [ControlDisclosureScreen] was accepted; Play requires the disclosure before this deep link. */
internal fun openAccessibilitySettings(context: Context) {
    val intent = Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
    runCatching { context.startActivity(intent) }
        .onFailure { android.util.Log.w("ControlDisclosure", "No Accessibility settings screen on this phone", it) }
}

/** Android 13+ blocks accessibility services of apps not installed from a store until "Allow restricted settings". */
internal fun isRestrictedSettingsLikely(context: Context): Boolean =
    runCatching {
        context.packageManager.getInstallSourceInfo(context.packageName).packageSource !=
            PackageInstaller.PACKAGE_SOURCE_STORE
    }.getOrDefault(true)

private val DISCLOSURE_PARAGRAPHS =
    listOf(
        R.string.screen_control_disclosure_uses,
        R.string.screen_control_disclosure_data,
        R.string.screen_control_disclosure_turn_off,
    )
