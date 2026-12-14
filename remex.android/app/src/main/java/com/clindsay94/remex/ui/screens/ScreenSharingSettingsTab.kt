package com.clindsay94.remex.ui.screens

import androidx.annotation.StringRes
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.ExperimentalMaterial3ExpressiveApi
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.nestedscroll.nestedScroll
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.clindsay94.remex.BuildConfig
import com.clindsay94.remex.R
import com.clindsay94.remex.data.SettingsManager
import com.clindsay94.remex.screenmirror.ControlOptIn
import com.clindsay94.remex.screenmirror.MirrorPreset
import com.clindsay94.remex.screenmirror.OptInStep
import com.clindsay94.remex.service.RemexControlService
import com.clindsay94.remex.ui.components.RemexFlexibleTopBar
import com.clindsay94.remex.ui.components.RemexHapticEvent
import com.clindsay94.remex.ui.components.RemexHaptics
import com.clindsay94.remex.ui.components.rememberRemexHaptics
import com.clindsay94.remex.ui.components.rememberRemexTopBarScrollBehavior
import com.clindsay94.remex.ui.navigation.Screen
import com.clindsay94.remex.ui.navigation.TabReselectEffect
import com.clindsay94.remex.ui.theme.rememberRemexButtonShapes
import kotlinx.coroutines.launch

/** Settings > Screen sharing (RemEx-lycq5): default picture quality, app picker, keep the screen on, PC control. */
@OptIn(ExperimentalMaterial3ExpressiveApi::class)
@Composable
internal fun ScreenSharingSettingsTab() {
    val context = LocalContext.current
    val settingsManager = remember { SettingsManager(context) }
    val scope = rememberCoroutineScope()
    val haptics = rememberRemexHaptics()
    val preset by settingsManager.screenDefaultPresetFlow.collectAsStateWithLifecycle(initialValue = MirrorPreset.BALANCED)
    val pickOneApp by settingsManager.screenPickOneAppFlow.collectAsStateWithLifecycle(initialValue = false)
    val keepOn by settingsManager.screenKeepOnFlow.collectAsStateWithLifecycle(initialValue = true)

    val tabScrollState = rememberScrollState()
    TabReselectEffect(Screen.Settings) { tabScrollState.animateScrollTo(0) }
    val topBarScrollBehavior = rememberRemexTopBarScrollBehavior()
    Scaffold(
        modifier = Modifier.nestedScroll(topBarScrollBehavior.nestedScrollConnection),
        topBar = {
            RemexFlexibleTopBar(
                title = stringResource(R.string.settings_tab_screen_sharing),
                scrollBehavior = topBarScrollBehavior,
            )
        },
    ) { innerPadding ->
        Column(
            modifier = Modifier.fillMaxSize().padding(innerPadding).padding(16.dp).verticalScroll(tabScrollState),
            verticalArrangement = Arrangement.spacedBy(16.dp),
        ) {
            Text(
                text = stringResource(R.string.screen_share_quality_title),
                style = MaterialTheme.typography.titleSmallEmphasized,
                color = MaterialTheme.colorScheme.primary,
            )
            Card(colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow)) {
                Column(modifier = Modifier.padding(vertical = 8.dp).selectableGroup()) {
                    MirrorPreset.entries.forEach { option ->
                        Row(
                            modifier =
                                Modifier.fillMaxWidth()
                                    .selectable(
                                        selected = option == preset,
                                        role = Role.RadioButton,
                                        onClick = {
                                            haptics.perform(RemexHapticEvent.Press)
                                            scope.launch { settingsManager.setScreenDefaultPreset(option) }
                                        },
                                    )
                                    .padding(horizontal = 16.dp, vertical = 8.dp),
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(12.dp),
                        ) {
                            RadioButton(selected = option == preset, onClick = null)
                            Text(stringResource(presetLabel(option)), style = MaterialTheme.typography.bodyMedium)
                        }
                    }
                }
            }

            Card(colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow)) {
                Column(modifier = Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    SwitchRow(R.string.screen_share_pick_app_title, R.string.screen_share_pick_app_summary, pickOneApp) { enabled ->
                        haptics.perform(RemexHaptics.toggle(enabled))
                        scope.launch { settingsManager.setScreenPickOneApp(enabled) }
                    }
                    HorizontalDivider()
                    SwitchRow(R.string.screen_share_keep_on_title, R.string.screen_share_keep_on_summary, keepOn) { enabled ->
                        haptics.perform(RemexHaptics.toggle(enabled))
                        scope.launch { settingsManager.setScreenKeepOn(enabled) }
                    }
                }
            }

            if (BuildConfig.CONTROL_ENABLED) {
                PcControlCard(settingsManager)
            }
        }
    }
}

@OptIn(ExperimentalMaterial3ExpressiveApi::class)
@Composable
private fun PcControlCard(settingsManager: SettingsManager) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val haptics = rememberRemexHaptics()
    val pcMayControl by settingsManager.pcMayControlFlow.collectAsStateWithLifecycle(initialValue = false)
    val consented by settingsManager.pcControlConsentedFlow.collectAsStateWithLifecycle(initialValue = false)
    val serviceOn by RemexControlService.connected.collectAsStateWithLifecycle()
    var showDisclosure by rememberSaveable { mutableStateOf(false) }
    val restricted = remember { isRestrictedSettingsLikely(context) }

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

    Card(colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow)) {
        Column(modifier = Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            SwitchRow(R.string.screen_control_title, R.string.screen_control_summary, pcMayControl) { enabled ->
                haptics.perform(RemexHaptics.toggle(enabled))
                applyOptIn(ControlOptIn.onSwitch(requestedOn = enabled, consented = consented, serviceEnabled = serviceOn))
            }
            if (pcMayControl && !serviceOn) {
                HorizontalDivider()
                Text(stringResource(R.string.screen_control_needs_service_title), style = MaterialTheme.typography.bodyMedium)
                Text(
                    stringResource(R.string.screen_control_needs_service_summary),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
                FilledTonalButton(
                    onClick = {
                        haptics.perform(RemexHapticEvent.Press)
                        applyOptIn(ControlOptIn.onSwitch(requestedOn = true, consented = consented, serviceEnabled = serviceOn))
                    },
                    shapes = rememberRemexButtonShapes(),
                ) { Text(stringResource(R.string.screen_control_needs_service_action)) }
                if (restricted) {
                    Text(
                        stringResource(R.string.screen_control_restricted_help),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                    TextButton(
                        onClick = {
                            haptics.perform(RemexHapticEvent.Press)
                            openAppPermissionSettings(context)
                        },
                        shapes = rememberRemexButtonShapes(),
                    ) { Text(stringResource(R.string.screen_control_restricted_action)) }
                }
            }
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
            },
        )
    }
}

@Composable
private fun SwitchRow(@StringRes title: Int, @StringRes summary: Int, checked: Boolean, onChange: (Boolean) -> Unit) {
    Row(
        modifier = Modifier.fillMaxWidth().toggleable(value = checked, role = Role.Switch, onValueChange = onChange),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Text(stringResource(title), style = MaterialTheme.typography.bodyMedium)
            Text(
                stringResource(summary),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        Switch(checked = checked, onCheckedChange = null)
    }
}

@StringRes
private fun presetLabel(preset: MirrorPreset): Int =
    when (preset) {
        MirrorPreset.SHARP -> R.string.screen_share_quality_sharp
        MirrorPreset.BALANCED -> R.string.screen_share_quality_balanced
        MirrorPreset.BATTERY -> R.string.screen_share_quality_battery
    }
