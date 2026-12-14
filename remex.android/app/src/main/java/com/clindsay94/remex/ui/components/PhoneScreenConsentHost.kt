package com.clindsay94.remex.ui.components

import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.media.projection.MediaProjectionConfig
import android.media.projection.MediaProjectionManager
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.clindsay94.remex.R
import com.clindsay94.remex.screenmirror.MirrorConsentPrompt
import com.clindsay94.remex.service.ScreenMirror
import com.clindsay94.remex.ui.screens.ScreenShareOpenRequests

/**
 * App-root overlay for a PC's screen share request (plan B-T6): the RemEx step naming the PC, then
 * Android's own capture dialog. A share this phone offered skips the RemEx step.
 */
@Composable
fun PhoneScreenConsentHost() {
    val context = LocalContext.current
    val haptics = rememberRemexHaptics()
    val pending by ScreenMirror.consent.collectAsStateWithLifecycle()
    val openRequest by ScreenShareOpenRequests.pending.collectAsStateWithLifecycle()
    // Saved so a rotation while Android's dialog is up still routes its result.
    var launchedFor by rememberSaveable { mutableStateOf<String?>(null) }
    val launcher =
        rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
            launchedFor?.let { ScreenMirror.onProjectionResult(it, result.resultCode, result.data) }
        }

    val pendingId = pending?.prompt?.requestId
    LaunchedEffect(openRequest, pendingId) {
        if (openRequest == null) return@LaunchedEffect
        ScreenShareOpenRequests.consume(pendingId)?.let { ScreenMirror.surface(it) }
    }

    val prompt = pending?.takeIf { it.surfaced }?.prompt ?: return
    if (launchedFor == prompt.requestId) return

    fun openAndroidDialog(p: MirrorConsentPrompt) {
        val intent = captureIntent(context, p.pickOneApp)
        if (intent == null) {
            ScreenMirror.decline(p.requestId)
            return
        }
        launchedFor = p.requestId
        try {
            launcher.launch(intent)
        } catch (e: ActivityNotFoundException) {
            ScreenMirror.decline(p.requestId)
        }
    }

    if (prompt.skipRemExStep) {
        LaunchedEffect(prompt.requestId) { openAndroidDialog(prompt) }
        return
    }

    AlertDialog(
        onDismissRequest = { ScreenMirror.decline(prompt.requestId) },
        title = { Text(stringResource(R.string.screen_share_consent_title, prompt.pcName)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Text(stringResource(R.string.screen_share_consent_body))
                if (prompt.control) Text(stringResource(R.string.screen_share_consent_control))
                if (prompt.lowBattery) {
                    Text(
                        stringResource(R.string.screen_share_consent_low_battery, prompt.batteryPercent),
                        color = MaterialTheme.colorScheme.error,
                    )
                }
            }
        },
        confirmButton = {
            TextButton(
                onClick = {
                    haptics.perform(RemexHapticEvent.Press)
                    openAndroidDialog(prompt)
                },
            ) { Text(stringResource(R.string.screen_share_consent_allow)) }
        },
        dismissButton = {
            TextButton(
                onClick = {
                    haptics.perform(RemexHapticEvent.Press)
                    ScreenMirror.decline(prompt.requestId)
                },
            ) { Text(stringResource(R.string.screen_share_consent_deny)) }
        },
    )
}

/** Whole display, or Android's app picker when "Let me pick one app" is on (the controller already folded in wantsControl). */
private fun captureIntent(context: Context, pickOneApp: Boolean): Intent? {
    val manager = context.getSystemService(MediaProjectionManager::class.java) ?: return null
    val config =
        if (pickOneApp) MediaProjectionConfig.createConfigForUserChoice() else MediaProjectionConfig.createConfigForDefaultDisplay()
    return manager.createScreenCaptureIntent(config)
}
