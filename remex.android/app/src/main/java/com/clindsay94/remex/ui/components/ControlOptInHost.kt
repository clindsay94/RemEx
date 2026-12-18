package com.clindsay94.remex.ui.components

import android.content.Context
import android.database.ContentObserver
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.clindsay94.remex.data.SettingsManager
import com.clindsay94.remex.screenmirror.ControlOptIn
import com.clindsay94.remex.screenmirror.ControlServiceStatus
import com.clindsay94.remex.screenmirror.ControlServiceStatusResolver
import com.clindsay94.remex.screenmirror.OptInStep
import com.clindsay94.remex.service.RemexControlService
import com.clindsay94.remex.ui.screens.ControlDisclosureScreen
import com.clindsay94.remex.ui.screens.openAccessibilitySettings
import kotlinx.coroutines.launch

/** A snapshot of "Let your PC control this phone" for one composition; [request] runs the opt-in flow. */
internal class ControlOptInController(
    val pcMayControl: Boolean,
    val consented: Boolean,
    val serviceStatus: ControlServiceStatus,
    private val onRequest: (Boolean) -> Unit,
) {
    fun request(on: Boolean) = onRequest(on)
}

/**
 * The only path to control consent and to Accessibility settings, for Home's offer and Settings > Screen sharing
 * alike. It shows [ControlDisclosureScreen] when needed; [onDeclined] runs after "No thanks" or Back.
 */
@Composable
internal fun rememberControlOptInController(settingsManager: SettingsManager, onDeclined: () -> Unit = {}): ControlOptInController {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val pcMayControl by settingsManager.pcMayControlFlow.collectAsStateWithLifecycle(initialValue = false)
    val consented by settingsManager.pcControlConsentedFlow.collectAsStateWithLifecycle(initialValue = false)
    val connected by RemexControlService.connected.collectAsStateWithLifecycle()
    var enabledServices by remember(context) { mutableStateOf(readEnabledServices(context)) }
    var showDisclosure by rememberSaveable { mutableStateOf(false) }
    val currentOnDeclined by rememberUpdatedState(onDeclined)

    // Back from Android's Accessibility settings lands on ON_RESUME; the observer covers changes made while RemEx stays
    // in front (split screen, a shortcut). Reading and observing this public secure setting needs no permission.
    LifecycleResumeEffect(context) {
        enabledServices = readEnabledServices(context)
        onPauseOrDispose {}
    }
    DisposableEffect(context) {
        val observer =
            object : ContentObserver(Handler(Looper.getMainLooper())) {
                override fun onChange(selfChange: Boolean) {
                    enabledServices = readEnabledServices(context)
                }
            }
        context.contentResolver.registerContentObserver(
            Settings.Secure.getUriFor(Settings.Secure.ENABLED_ACCESSIBILITY_SERVICES),
            false,
            observer,
        )
        onDispose { context.contentResolver.unregisterContentObserver(observer) }
    }

    val status =
        ControlServiceStatusResolver.resolve(
            connected = connected,
            enabledServices = enabledServices,
            packageName = context.packageName,
            className = RemexControlService::class.java.name,
        )
    val serviceOn = status == ControlServiceStatus.CONNECTED

    fun applyOptIn(step: OptInStep) {
        when (step) {
            OptInStep.SHOW_DISCLOSURE -> showDisclosure = true
            OptInStep.SET_ON -> scope.launch { settingsManager.setPcMayControl(true) }
            OptInStep.SET_ON_THEN_OPEN_SETTINGS ->
                scope.launch {
                    settingsManager.setPcMayControl(true)
                    openAccessibilitySettings(context)
                }
            OptInStep.SET_OFF -> scope.launch { settingsManager.setPcMayControl(false) }
        }
    }

    if (showDisclosure) {
        ControlDisclosureScreen(
            opensSettings = ControlOptIn.onDisclosure(accepted = true, serviceEnabled = serviceOn) == OptInStep.SET_ON_THEN_OPEN_SETTINGS,
            onAgree = {
                showDisclosure = false
                // Consent lands first: setPcMayControl refuses true until it is recorded.
                scope.launch {
                    settingsManager.recordPcControlConsent()
                    applyOptIn(ControlOptIn.onDisclosure(accepted = true, serviceEnabled = serviceOn))
                }
            },
            onDecline = {
                showDisclosure = false
                applyOptIn(ControlOptIn.onDisclosure(accepted = false, serviceEnabled = serviceOn))
                currentOnDeclined()
            },
        )
    }

    return ControlOptInController(
        pcMayControl = pcMayControl,
        consented = consented,
        serviceStatus = status,
        onRequest = { on -> applyOptIn(ControlOptIn.onSwitch(requestedOn = on, consented = consented, serviceEnabled = serviceOn)) },
    )
}

private fun readEnabledServices(context: Context): String? =
    Settings.Secure.getString(context.contentResolver, Settings.Secure.ENABLED_ACCESSIBILITY_SERVICES)
