package com.clindsay94.remex.ui.screens

import androidx.annotation.StringRes
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.KeyboardArrowRight
import androidx.compose.material.icons.filled.Bedtime
import androidx.compose.material.icons.filled.Computer
import androidx.compose.material.icons.filled.Dashboard
import androidx.compose.material.icons.filled.Edit
import androidx.compose.material.icons.filled.FolderOpen
import androidx.compose.material.icons.filled.LinkOff
import androidx.compose.material.icons.filled.Lock
import androidx.compose.material.icons.filled.SwapHoriz
import androidx.compose.material.icons.filled.PowerSettingsNew
import androidx.compose.material.icons.filled.Route
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.Checkbox
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExperimentalMaterial3ExpressiveApi
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialShapes
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarDuration
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.SheetValue
import androidx.compose.material3.rememberBottomSheetState
import androidx.compose.material3.toShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.nestedscroll.nestedScroll
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.tooling.preview.Preview
import androidx.compose.ui.unit.dp
import androidx.compose.foundation.selection.toggleable
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleStartEffect
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.repeatOnLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.compose.runtime.rememberCoroutineScope
import com.clindsay94.remex.BuildConfig
import com.clindsay94.remex.R
import com.clindsay94.remex.RemexClientManager
import com.clindsay94.remex.data.SettingsManager
import com.clindsay94.remex.ui.components.rememberControlOptInController
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.launch
import com.clindsay94.remex.service.ScreenMirror
import com.clindsay94.remex.TelemetryDemand
import com.clindsay94.remex.DesktopPeekDemand
import com.clindsay94.remex.data.DesktopPeekState
import com.clindsay94.remex.data.HomePinsState
import com.clindsay94.remex.ui.components.DesktopPeekThumbnail
import android.graphics.Bitmap
import com.clindsay94.remex.data.KnownPcEntry
import com.clindsay94.remex.routines.RoutineReasonText
import com.clindsay94.remex.ui.components.LinkGlyph
import com.clindsay94.remex.ui.components.RemexFlexibleTopBar
import com.clindsay94.remex.ui.components.rememberRemexTopBarScrollBehavior
import com.clindsay94.remex.ui.navigation.NavDestination
import com.clindsay94.remex.ui.navigation.Screen
import com.clindsay94.remex.ui.navigation.TabReselectEffect
import com.clindsay94.remex.ui.telemetry.SensorAccents
import com.clindsay94.remex.ui.theme.CardShapes
import com.clindsay94.remex.ui.theme.AnimatedValueText
import com.clindsay94.remex.ui.theme.RemExTheme
import com.clindsay94.remex.ui.theme.SENSORS_CONTAINER_KEY
import com.clindsay94.remex.ui.theme.rememberContainerTransformModifier
import com.clindsay94.remex.ui.theme.rememberRemexButtonShapes
import com.clindsay94.remex.ui.components.RemexHapticEvent
import com.clindsay94.remex.ui.components.rememberRemexHaptics
import androidx.compose.material3.ButtonDefaults
import com.clindsay94.remex.ui.components.RemexHaptics
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.Animatable
import androidx.compose.foundation.BorderStroke
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import com.clindsay94.remex.ui.theme.LocalReducedMotion
import kotlinx.coroutines.flow.filter

/** Everything Home draws, assembled by [HomeScreen] so [HomeScreenContent] stays previewable. */
data class HomeUiState(
        val isConnected: Boolean = false,
        val isConnecting: Boolean = false,
        /**
         * Connected, but the PC no longer recognises this phone (sweep P3): the PC card says it
         * needs pairing and offers Pair instead of "Online" and quick actions it would refuse.
         */
        val needsPairing: Boolean = false,
        /** What the PC card calls the connected PC; null while disconnected. */
        val pcName: String? = null,
        val uptime: PcUptime? = null,
        /** Lock / Sleep, already filtered by what the PC advertised. */
        val quickActions: List<String> = HomeLogic.QUICK_ACTIONS,
        /** Paired PCs the connect card offers, most recently connected first. */
        val knownPcs: List<KnownPcEntry> = emptyList(),
        /** The other paired PCs the connected card's Switch PC offers ([HomeLogic.switchPcTargets]). */
        val switchTargets: List<KnownPcEntry> = emptyList(),
        val pins: HomePinsState = HomePinsState(),
        val sensors: List<TelemetrySensor> = emptyList(),
        val recent: List<RecentActivity> = emptyList(),
        val cornerRadius: Int = CardShapes.DEFAULT_CORNER_RADIUS_DP,
        /**
         * Why the last connect failed, already in plain words, or null (3.0 comb, qr-home-no-perms).
         * Home starts connections too (its Connect, and a scanned QR code lands here), so it has to
         * say when one fails rather than sit on "Offline".
         */
        val connectionError: String? = null,
        /** The wrong-PIN wait that came with [connectionError], counted down under it. */
        val pairingBlockedUntil: Long? = null,
        /** The error is a refusal only the app's settings page can undo; offer it. */
        val errorOpensAppSettings: Boolean = false,
        /** The live picture of the PC's screen on the PC card (RemEx-xxz5f); Hidden draws nothing. */
        val desktopPeek: DesktopPeekState<Bitmap> = DesktopPeekState.Hidden,
        /** The PC came back after a while and the PC card has not played it yet (RemEx-d1od5). */
        val pcArrivalPending: Boolean = false,
        /** "Show this phone on PC", or "Sharing screen" with Stop (RemEx-lycq5). */
        val screenShare: HomeScreenShare = HomeScreenShare.Hidden,
)

/** How many paired PCs the connect card lists before "Other PCs" takes over. */
private const val CONNECT_CARD_MAX_PCS = 3

/** How far the PC card grows at the top of its arrival swell; kept small so it reads as a breath. */
private const val ARRIVAL_PULSE_SCALE = 0.015f

/**
 * Home, the first tab (refresh spec, Navigation slot 1): the PC card, pinned sensors, Open Sensors,
 * shortcuts and recent activity (RemEx-wqo7a.6).
 *
 * The pinned sensors are the PC Home's own list, kept in step both ways through `home_pins_sync`;
 * an older PC gets a list kept on this phone instead ([HomePinsState.syncSupported]).
 */
@Composable
fun HomeScreen(
        onNavigateToConnection: () -> Unit,
        onOpenDestination: (NavDestination) -> Unit,
        connectionViewModel: ConnectionViewModel,
        /** Opens the stream route; the PC card's live peek starts it. */
        onStartStream: () -> Unit = {},
        /** Home is the settled, visible pager page; the live peek runs only then. */
        isPageActive: Boolean = true,
        viewModel: HomeViewModel = viewModel(),
) {
    // Home is composed only while it is the visible pager page (beyondViewportPageCount = 0), and
    // this observer also stops the parse when the app goes to the background.
    LifecycleStartEffect(viewModel) {
        viewModel.setVisible(true)
        onStopOrDispose { viewModel.setVisible(false) }
    }

    val isConnected by viewModel.isConnected.collectAsStateWithLifecycle()
    val isConnecting by viewModel.isConnecting.collectAsStateWithLifecycle()
    val needsPairing by RemexClientManager.needsPairing.collectAsStateWithLifecycle()
    val host by viewModel.connectedHost.collectAsStateWithLifecycle()
    val hostMachineName by viewModel.hostMachineName.collectAsStateWithLifecycle()
    val powerVerbs by viewModel.powerVerbs.collectAsStateWithLifecycle()
    val uptime by viewModel.uptime.collectAsStateWithLifecycle()
    val sensors by viewModel.sensors.collectAsStateWithLifecycle()
    val pins by viewModel.homePins.collectAsStateWithLifecycle()
    // Home holds the telemetry lease while it's on screen (Leanness K8): its pinned tiles read it,
    // and so does the PC card's uptime line, which froze when the lease depended on having pins.
    // The PC still pauses the stream on every other tab and in the background.
    TelemetryLeaseEffect(TelemetryDemand.HOME_PINNED)
    DesktopPeekLeaseEffect(DesktopPeekDemand.HOME_PC_CARD, active = isPageActive)
    val desktopPeek by RemexClientManager.desktopPeek.collectAsStateWithLifecycle()
    // Lifecycle-aware on purpose: an arrival that lands while the app is in the background stays
    // pending until Home is started again, so it plays when it can be seen.
    val pcArrivalPending by viewModel.pcArrivalPending.collectAsStateWithLifecycle()
    val history by viewModel.routineHistory.collectAsStateWithLifecycle()
    val mirrorState by ScreenMirror.state.collectAsStateWithLifecycle()
    val context = LocalContext.current
    val cornerRadius by viewModel.cardCornerRadius.collectAsStateWithLifecycle()
    val knownPcRows by connectionViewModel.knownPcRows.collectAsStateWithLifecycle()
    val connectionError by connectionViewModel.connectionError.collectAsStateWithLifecycle()
    val pairingBlockedUntil by connectionViewModel.pairingBlockedUntil.collectAsStateWithLifecycle()
    val isCertMismatch by connectionViewModel.isCertMismatch.collectAsStateWithLifecycle()
    val errorOpensAppSettings by connectionViewModel.errorOpensAppSettings.collectAsStateWithLifecycle()
    val snackbarHostState = remember { SnackbarHostState() }
    // The same permission gate as the Connection screen (3.0 comb, qr-home-no-perms): Home's Connect
    // used to skip it, so on Android 17 the attempt failed on a LAN socket with nothing asked.
    val permissionGate =
            rememberConnectPermissionGate { permanently -> connectionViewModel.reportLocalNetworkRefused(permanently) }
    val certChangedMessage = stringResource(R.string.connection_error_cert_changed)
    val settingsManager = remember(context) { SettingsManager(context) }
    val scope = rememberCoroutineScope()
    val control =
            if (BuildConfig.CONTROL_ENABLED) {
                rememberControlOptInController(settingsManager) {
                    scope.launch { settingsManager.dismissPcControlHomeOffer() }
                }
            } else {
                null
            }
    // One combined read, so the row can't flash between the two flows' first values.
    val showControlOffer by
            remember(settingsManager) {
                        combine(settingsManager.pcControlConsentedFlow, settingsManager.pcControlHomeOfferDismissedFlow) { consented, dismissed ->
                            HomeControlOfferLogic.visible(BuildConfig.CONTROL_ENABLED, consented, dismissed)
                        }
                    }
                    .collectAsStateWithLifecycle(initialValue = false)

    // A result is shown only while Home is started, never minutes later somewhere else.
    val lifecycleOwner = LocalLifecycleOwner.current
    LaunchedEffect(lifecycleOwner) {
        lifecycleOwner.repeatOnLifecycle(Lifecycle.State.STARTED) {
            viewModel.messages.collect { message ->
                snackbarHostState.showSnackbar(message, duration = SnackbarDuration.Short)
            }
        }
    }

    val state =
            HomeUiState(
                    isConnected = isConnected,
                    isConnecting = isConnecting,
                    needsPairing = isConnected && needsPairing,
                    pcName = host?.takeIf { isConnected }?.let { HomeLogic.pcName(it, knownPcRows, hostMachineName) },
                    uptime = uptime,
                    quickActions = HomeLogic.QUICK_ACTIONS.filter { HomeLogic.isQuickActionOffered(it, powerVerbs) },
                    knownPcs = knownPcRows.filter { it.isTrusted },
                    switchTargets = HomeLogic.switchPcTargets(knownPcRows, host?.takeIf { isConnected }),
                    pins = pins,
                    sensors = sensors,
                    recent = HomeLogic.recentActivity(history, knownPcRows),
                    cornerRadius = cornerRadius,
                    connectionError =
                            connectionError?.takeUnless { isConnected }?.let { if (isCertMismatch) certChangedMessage else it },
                    pairingBlockedUntil = pairingBlockedUntil?.takeUnless { isConnected || isCertMismatch },
                    errorOpensAppSettings = errorOpensAppSettings,
                    desktopPeek = desktopPeek,
                    pcArrivalPending = isConnected && pcArrivalPending,
                    screenShare = HomeScreenShareLogic.of(isConnected, isConnected && needsPairing, mirrorState),
            )

    HomeScreenContent(
            state = state,
            snackbarHostState = snackbarHostState,
            onQuickAction = viewModel::sendQuickAction,
            onConnectTo = { entry ->
                permissionGate.connect(entry.address) { connectionViewModel.connectToKnownPc(entry) }
            },
            onDismissError = connectionViewModel::clearError,
            onWakePc = viewModel::wakePc,
            onSetPinned = viewModel::setHomePin,
            onNavigateToConnection = onNavigateToConnection,
            onOpenDestination = onOpenDestination,
            onPair = {
                ConnectionOpenRequests.requestAddPc()
                onNavigateToConnection()
            },
            onDisconnect = viewModel::disconnect,
            onStartStream = onStartStream,
            onTakePcArrival = viewModel::takePcArrival,
            onShareScreen = { ScreenMirror.offerFromPhone(context) },
            onStopSharing = ScreenMirror::stopFromPhone,
            showControlOffer = showControlOffer && control != null,
            onOpenControlOffer = { control?.request(true) },
    )
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun HomeScreenContent(
        state: HomeUiState,
        onQuickAction: (String) -> Unit,
        onConnectTo: (KnownPcEntry) -> Unit,
        onWakePc: () -> Unit,
        onSetPinned: (String, Boolean) -> Unit,
        onNavigateToConnection: () -> Unit,
        onOpenDestination: (NavDestination) -> Unit,
        snackbarHostState: SnackbarHostState = remember { SnackbarHostState() },
        /** Connection > Add a PC, for a PC that needs pairing again, and for a phone with no PCs yet. */
        onPair: () -> Unit = onNavigateToConnection,
        onDismissError: () -> Unit = {},
        onDisconnect: () -> Unit = {},
        onStartStream: () -> Unit = {},
        /** Takes the pending arrival; true when the PC card should play it. */
        onTakePcArrival: suspend () -> Boolean = { false },
        onShareScreen: () -> Unit = {},
        onStopSharing: () -> Unit = {},
        showControlOffer: Boolean = false,
        onOpenControlOffer: () -> Unit = {},
) {
    val haptics = rememberRemexHaptics()
    val scrollBehavior = rememberRemexTopBarScrollBehavior()
    var showPinSheet by rememberSaveable { mutableStateOf(false) }
    var showSwitchSheet by rememberSaveable { mutableStateOf(false) }
    val tileShape = CardShapes.shapeFor(CardShapes.ROUNDED_RECTANGLE, state.cornerRadius)
    val scrollState = rememberScrollState()
    // Tapping Home while on Home goes back to the top (3.0 comb, no-reselect).
    TabReselectEffect(Screen.Home) { scrollState.animateScrollTo(0) }

    Scaffold(
            modifier = Modifier.nestedScroll(scrollBehavior.nestedScrollConnection),
            topBar = {
                RemexFlexibleTopBar(
                        title = stringResource(R.string.screen_home_title),
                        subtitle = stringResource(R.string.screen_home_subtitle),
                        scrollBehavior = scrollBehavior
                )
            },
            snackbarHost = { SnackbarHost(snackbarHostState, modifier = Modifier.navigationBarsPadding()) }
    ) { innerPadding ->
        Column(
                modifier =
                        Modifier.fillMaxSize()
                                .padding(innerPadding)
                                .verticalScroll(scrollState)
                                .padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(CardShapes.CARD_SPACING_DP.dp)
        ) {
            if (state.isConnected) {
                PcCard(
                        state = state,
                        shape = tileShape,
                        onQuickAction = onQuickAction,
                        onPair = onPair,
                        onSwitchPc = {
                            if (HomeLogic.switchPcOpensSheet(state.switchTargets)) showSwitchSheet = true
                            else onNavigateToConnection()
                        },
                        onDisconnect = onDisconnect,
                        onStartStream = onStartStream,
                        onTakePcArrival = onTakePcArrival,
                        onShareScreen = onShareScreen,
                        onStopSharing = onStopSharing,
                )
            } else {
                ConnectCard(
                        state = state,
                        shape = tileShape,
                        onConnectTo = onConnectTo,
                        onWakePc = onWakePc,
                        onNavigateToConnection = onNavigateToConnection,
                        onAddPc = onPair,
                        onDismissError = onDismissError,
                )
            }

            HomeControlOffer(visible = showControlOffer, onOpen = onOpenControlOffer, shape = tileShape)

            PinnedSensorsSection(
                    state = state,
                    shape = tileShape,
                    onEdit = {
                        haptics.perform(RemexHapticEvent.Press)
                        showPinSheet = true
                    },
            )

            OpenSensorsCard(
                    shape = tileShape,
                    onClick = {
                        haptics.perform(RemexHapticEvent.Press)
                        onOpenDestination(Screen.Dashboard)
                    }
            )

            ShortcutsSection(shape = tileShape, onOpenDestination = onOpenDestination)

            if (state.recent.isNotEmpty()) {
                RecentActivitySection(recent = state.recent, shape = tileShape)
            }
        }
    }

    if (showPinSheet) {
        PinSheet(
                state = state,
                onSetPinned = onSetPinned,
                onDismiss = { showPinSheet = false },
        )
    }

    // Disconnected (or the targets gone) while it was open: there is nothing left to switch from.
    if (showSwitchSheet && state.isConnected && state.switchTargets.isNotEmpty()) {
        SwitchPcSheet(
                targets = state.switchTargets,
                onPick = { entry ->
                    showSwitchSheet = false
                    onConnectTo(entry)
                },
                onManage = {
                    showSwitchSheet = false
                    onNavigateToConnection()
                },
                onDismiss = { showSwitchSheet = false },
        )
    }
}

/** Switch PC's quick list (RemEx-172ba): the other paired PCs, one tap each, plus the PCs page. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun SwitchPcSheet(
        targets: List<KnownPcEntry>,
        onPick: (KnownPcEntry) -> Unit,
        onManage: () -> Unit,
        onDismiss: () -> Unit,
) {
    val haptics = rememberRemexHaptics()
    val buttonShapes = rememberRemexButtonShapes()
    ModalBottomSheet(
            onDismissRequest = onDismiss,
            sheetState = rememberBottomSheetState(initialValue = SheetValue.Hidden, enabledValues = setOf(SheetValue.Hidden, SheetValue.Expanded)),
    ) {
        Column(
                modifier = Modifier.fillMaxWidth().padding(horizontal = 24.dp).navigationBarsPadding(),
                verticalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            Text(stringResource(R.string.home_switch_pc_title), style = MaterialTheme.typography.titleLarge)
            targets.forEach { pc ->
                Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.fillMaxWidth().heightIn(min = 56.dp)) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                                pc.displayName,
                                style = MaterialTheme.typography.bodyLarge,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis
                        )
                        if (pc.isNamed) {
                            Text(
                                    pc.address,
                                    style = MaterialTheme.typography.bodySmall,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis
                            )
                        }
                    }
                    Spacer(Modifier.width(8.dp))
                    Button(
                            onClick = {
                                haptics.perform(RemexHapticEvent.Press)
                                onPick(pc)
                            },
                            shapes = buttonShapes,
                    ) { Text(stringResource(R.string.button_connect)) }
                }
            }
            TextButton(
                    onClick = onManage,
                    shapes = buttonShapes,
                    contentPadding = ButtonDefaults.TextButtonContentPadding,
                    modifier = Modifier.align(Alignment.End)
            ) { Text(stringResource(R.string.home_manage_pcs)) }
            Spacer(Modifier.height(8.dp))
        }
    }
}

// ── PC card ─────────────────────────────────────────────────────────────────────────────────────

@OptIn(ExperimentalMaterial3ExpressiveApi::class)
@Composable
private fun PcBadge(online: Boolean) {
    // The cookie is an accent, not a container (refresh spec, "Principles"): it holds one icon.
    // Its colours ease between online and not (phase 6) instead of switching in one frame.
    val effects = MaterialTheme.motionScheme.defaultEffectsSpec<Color>()
    val container by
            animateColorAsState(
                    if (online) MaterialTheme.colorScheme.primaryContainer
                    else MaterialTheme.colorScheme.surfaceContainerHighest,
                    effects,
                    label = "pcBadgeContainer"
            )
    val tint by
            animateColorAsState(
                    if (online) MaterialTheme.colorScheme.onPrimaryContainer
                    else MaterialTheme.colorScheme.onSurfaceVariant,
                    effects,
                    label = "pcBadgeTint"
            )
    Box(
            modifier =
                    Modifier.size(56.dp)
                            .clip(MaterialShapes.Cookie9Sided.toShape())
                            .background(container),
            contentAlignment = Alignment.Center
    ) {
        Icon(
                Icons.Default.Computer,
                contentDescription = null,
                tint = tint,
                modifier = Modifier.size(28.dp)
        )
    }
}

@Composable
private fun StatusChip(@StringRes label: Int, online: Boolean) {
    // A status pill: tertiary-free tonal colours that ease when the state changes (phase 6).
    val effects = MaterialTheme.motionScheme.defaultEffectsSpec<Color>()
    val container by
            animateColorAsState(
                    if (online) MaterialTheme.colorScheme.secondaryContainer
                    else MaterialTheme.colorScheme.surfaceContainerHighest,
                    effects,
                    label = "statusChipContainer"
            )
    val content by
            animateColorAsState(
                    if (online) MaterialTheme.colorScheme.onSecondaryContainer
                    else MaterialTheme.colorScheme.onSurfaceVariant,
                    effects,
                    label = "statusChipContent"
            )
    val dot by
            animateColorAsState(
                    if (online) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.outline,
                    effects,
                    label = "statusChipDot"
            )
    Surface(shape = CircleShape, color = container, contentColor = content) {
        Row(
                modifier = Modifier.padding(horizontal = 10.dp, vertical = 4.dp),
                verticalAlignment = Alignment.CenterVertically
        ) {
            Box(
                    Modifier.size(8.dp)
                            .clip(CircleShape)
                            .background(dot)
            )
            Spacer(Modifier.width(6.dp))
            Text(stringResource(label), style = MaterialTheme.typography.labelMedium)
        }
    }
}

@OptIn(ExperimentalMaterial3ExpressiveApi::class)
@Composable
private fun PcCard(
        state: HomeUiState,
        shape: androidx.compose.ui.graphics.Shape,
        onQuickAction: (String) -> Unit,
        onPair: () -> Unit,
        onSwitchPc: () -> Unit,
        onDisconnect: () -> Unit,
        onStartStream: () -> Unit,
        onTakePcArrival: suspend () -> Boolean,
        onShareScreen: () -> Unit,
        onStopSharing: () -> Unit,
) {
    val haptics = rememberRemexHaptics()
    var confirming by rememberSaveable { mutableStateOf<String?>(null) }
    val buttonShapes = rememberRemexButtonShapes()

    // The PC came back after a while (RemEx-d1od5): one buzz, and one swell of a primary ring and a
    // hair of scale. Reduced motion keeps the buzz and drops the swell. A ring rather than a tinted
    // container so the card's text keeps its contrast under every seed, style and contrast level.
    val reducedMotion by rememberUpdatedState(LocalReducedMotion.current)
    val arrivalPending by rememberUpdatedState(state.pcArrivalPending)
    val takePcArrival by rememberUpdatedState(onTakePcArrival)
    val swellSpec by rememberUpdatedState(MaterialTheme.motionScheme.slowEffectsSpec<Float>())
    val arrivalPulse = remember { Animatable(0f) }
    // Collected, not keyed on the flag: taking the arrival clears it, and a keyed effect would
    // cancel its own swell.
    LaunchedEffect(Unit) {
        snapshotFlow { arrivalPending }.filter { it }.collect {
            if (!takePcArrival()) return@collect
            haptics.perform(RemexHapticEvent.PcArrived)
            if (reducedMotion) return@collect
            arrivalPulse.animateTo(1f, swellSpec)
            arrivalPulse.animateTo(0f, swellSpec)
        }
    }
    val pulse = arrivalPulse.value

    Card(
            modifier = Modifier.fillMaxWidth().graphicsLayer {
                val scale = 1f + ARRIVAL_PULSE_SCALE * arrivalPulse.value
                scaleX = scale
                scaleY = scale
            },
            shape = shape,
            colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainer),
            border = if (pulse > 0f) BorderStroke(2.dp, MaterialTheme.colorScheme.primary.copy(alpha = pulse)) else null,
    ) {
        Column(modifier = Modifier.fillMaxWidth().padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                PcBadge(online = !state.needsPairing)
                Spacer(Modifier.width(16.dp))
                Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Text(
                            state.pcName.orEmpty(),
                            style = MaterialTheme.typography.titleMedium,
                            color = MaterialTheme.colorScheme.onSurface,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis
                    )
                    // One call site, so the pill eases between the two states instead of being
                    // replaced by a second pill.
                    StatusChip(
                            if (state.needsPairing) R.string.connection_known_pc_needs_pairing else R.string.home_pc_online,
                            online = !state.needsPairing
                    )
                    state.uptime?.takeUnless { state.needsPairing }?.let { up ->
                        val parts =
                                HomeLogic.uptimeParts(up).map { (unit, n) ->
                                    when (unit) {
                                        UptimeUnit.DAYS -> stringResource(R.string.home_pc_uptime_days, n)
                                        UptimeUnit.HOURS -> stringResource(R.string.home_pc_uptime_hours, n)
                                        UptimeUnit.MINUTES -> stringResource(R.string.home_pc_uptime_minutes, n)
                                    }
                                }
                        Text(
                                stringResource(R.string.home_pc_uptime, parts.joinToString(" ")),
                                style = MaterialTheme.typography.bodyMedium,
                                color = MaterialTheme.colorScheme.onSurfaceVariant
                        )
                    }
                }
            }
            if (!state.needsPairing) {
                DesktopPeekThumbnail(state = state.desktopPeek, onClick = onStartStream)
            }
            HomeScreenShareSection(share = state.screenShare, onShare = onShareScreen, onStop = onStopSharing)
            if (state.needsPairing) {
                // Lock and Sleep would be refused like everything else, so Pair takes their place.
                Text(
                        stringResource(R.string.pairing_needed_body),
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                )
                Button(
                        onClick = {
                            haptics.perform(RemexHapticEvent.Press)
                            onPair()
                        },
                        shapes = buttonShapes,
                        modifier = Modifier.fillMaxWidth()
                ) { Text(stringResource(R.string.connection_known_pc_pair_confirm)) }
            } else if (state.quickActions.isNotEmpty()) {
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    state.quickActions.forEach { action ->
                        FilledTonalButton(
                                onClick = {
                                    // A tap that only opens the confirm dialog is a press; the
                                    // dialog's own button is the confirmation.
                                    if (HomeLogic.needsConfirmation(action)) {
                                        haptics.perform(RemexHapticEvent.Press)
                                        confirming = action
                                    } else {
                                        haptics.perform(RemexHapticEvent.CommandSent)
                                        onQuickAction(action)
                                    }
                                },
                                shapes = buttonShapes,
                                modifier = Modifier.weight(1f)
                        ) {
                            Icon(quickActionIcon(action), contentDescription = null, modifier = Modifier.size(18.dp))
                            Spacer(Modifier.width(8.dp))
                            Text(stringResource(quickActionLabel(action)))
                        }
                    }
                }
            }
            // Switch PC and Disconnect (RemEx-172ba). Shown when the PC needs pairing too: leaving a
            // PC that no longer knows this phone is exactly when they are wanted.
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(
                        onClick = {
                            haptics.perform(RemexHapticEvent.Press)
                            onSwitchPc()
                        },
                        shapes = buttonShapes,
                        modifier = Modifier.weight(1f)
                ) {
                    Icon(Icons.Default.SwapHoriz, contentDescription = null, modifier = Modifier.size(18.dp))
                    Spacer(Modifier.width(8.dp))
                    Text(stringResource(R.string.home_switch_pc), maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
                OutlinedButton(
                        onClick = {
                            haptics.perform(RemexHapticEvent.Press)
                            onDisconnect()
                        },
                        shapes = buttonShapes,
                        modifier = Modifier.weight(1f)
                ) {
                    Icon(Icons.Default.LinkOff, contentDescription = null, modifier = Modifier.size(18.dp))
                    Spacer(Modifier.width(8.dp))
                    Text(stringResource(R.string.home_disconnect), maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
            }
        }
    }

    confirming?.let { action ->
        AlertDialog(
                onDismissRequest = { confirming = null },
                title = { Text(stringResource(R.string.remote_control_confirm_choice)) },
                text = { Text(stringResource(quickActionLabel(action))) },
                confirmButton = {
                    TextButton(onClick = {
                        haptics.perform(RemexHapticEvent.Confirm)
                        confirming = null
                        onQuickAction(action)
                    },
                        shapes = rememberRemexButtonShapes(),
                        contentPadding = ButtonDefaults.TextButtonContentPadding,
                    ) { Text(stringResource(quickActionLabel(action))) }
                },
                dismissButton = {
                    TextButton(onClick = { confirming = null }, shapes = rememberRemexButtonShapes(), contentPadding = ButtonDefaults.TextButtonContentPadding) { Text(stringResource(R.string.button_cancel)) }
                }
        )
    }
}

private fun quickActionIcon(action: String): ImageVector =
        when (action) {
            "Sleep" -> Icons.Default.Bedtime
            else -> Icons.Default.Lock
        }

@StringRes
private fun quickActionLabel(action: String): Int =
        when (action) {
            "Sleep" -> R.string.rc_sleep
            else -> R.string.rc_lock_pc
        }

/** Disconnected, the PC card is the connect card: known PCs, Connect, and Wake. */
@Composable
private fun ConnectCard(
        state: HomeUiState,
        shape: androidx.compose.ui.graphics.Shape,
        onConnectTo: (KnownPcEntry) -> Unit,
        onWakePc: () -> Unit,
        onNavigateToConnection: () -> Unit,
        onAddPc: () -> Unit,
        onDismissError: () -> Unit,
) {
    val haptics = rememberRemexHaptics()
    val buttonShapes = rememberRemexButtonShapes()
    val context = LocalContext.current
    Card(
            modifier = Modifier.fillMaxWidth(),
            shape = shape,
            colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainer)
    ) {
        Column(modifier = Modifier.fillMaxWidth().padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                PcBadge(online = false)
                Spacer(Modifier.width(16.dp))
                Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Text(
                            stringResource(R.string.dashboard_not_connected),
                            style = MaterialTheme.typography.titleMedium,
                            color = MaterialTheme.colorScheme.onSurface
                    )
                    StatusChip(
                            if (state.isConnecting) R.string.home_pc_connecting else R.string.home_pc_offline,
                            online = false
                    )
                }
            }

            // The last attempt's failure, in plain words (3.0 comb, qr-home-no-perms): a Connect here
            // or a scanned QR code that fails used to leave Home saying only "Offline".
            state.connectionError?.let { error ->
                Surface(
                        shape = MaterialTheme.shapes.medium,
                        color = MaterialTheme.colorScheme.errorContainer,
                        contentColor = MaterialTheme.colorScheme.onErrorContainer,
                        modifier = Modifier.fillMaxWidth()
                ) {
                    Column(modifier = Modifier.padding(start = 12.dp, top = 12.dp, end = 4.dp, bottom = 4.dp)) {
                        Text(error, style = MaterialTheme.typography.bodyMedium)
                        state.pairingBlockedUntil?.let { PairingBlockCountdown(it, color = MaterialTheme.colorScheme.onErrorContainer) }
                        Row(modifier = Modifier.align(Alignment.End)) {
                            if (state.errorOpensAppSettings) {
                                TextButton(
                                        onClick = {
                                            haptics.perform(RemexHapticEvent.Press)
                                            openAppPermissionSettings(context)
                                        },
                                        shapes = buttonShapes,
                                        contentPadding = ButtonDefaults.TextButtonContentPadding,
                                        colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.onErrorContainer)
                                ) { Text(stringResource(R.string.button_open_app_settings)) }
                            }
                            TextButton(
                                    onClick = onDismissError,
                                    shapes = buttonShapes,
                                    contentPadding = ButtonDefaults.TextButtonContentPadding,
                                    colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.onErrorContainer)
                            ) { Text(stringResource(R.string.button_dismiss)) }
                        }
                    }
                }
            }

            val pcs = state.knownPcs.take(CONNECT_CARD_MAX_PCS)
            if (pcs.isEmpty()) {
                Text(
                        stringResource(R.string.home_connect_body_none),
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                )
                // Straight to Add a PC, which is what the line above asks for (3.0 comb,
                // home-firstrun-card): "Connect" opened Connection with nothing to connect to.
                Button(
                        onClick = {
                            haptics.perform(RemexHapticEvent.Press)
                            onAddPc()
                        },
                        shapes = buttonShapes,
                        modifier = Modifier.fillMaxWidth()
                ) { Text(stringResource(R.string.connection_add_pc)) }
            } else {
                pcs.forEach { pc ->
                    Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.fillMaxWidth()) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                    pc.displayName,
                                    style = MaterialTheme.typography.bodyLarge,
                                    color = MaterialTheme.colorScheme.onSurface,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis
                            )
                            if (pc.isNamed) {
                                Text(
                                        pc.address,
                                        style = MaterialTheme.typography.bodySmall,
                                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis
                                )
                            }
                        }
                        Spacer(Modifier.width(8.dp))
                        Button(
                                onClick = {
                                    haptics.perform(RemexHapticEvent.Press)
                                    onConnectTo(pc)
                                },
                                shapes = buttonShapes,
                                enabled = !state.isConnecting
                        ) { Text(stringResource(R.string.button_connect)) }
                    }
                }
            }

            // No Wake with no PC to wake (3.0 comb, home-firstrun-card): it could only fail, and its
            // error pointed at a MAC setting the person has no reason to know about yet.
            if (HomeLogic.connectCardOffersWake(state.knownPcs.size)) {
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                    OutlinedButton(
                            onClick = {
                                haptics.perform(RemexHapticEvent.CommandSent)
                                onWakePc()
                            },
                            shapes = buttonShapes,
                    ) {
                        Icon(Icons.Default.PowerSettingsNew, contentDescription = null, modifier = Modifier.size(18.dp))
                        Spacer(Modifier.width(8.dp))
                        Text(stringResource(R.string.dashboard_wake_pc))
                    }
                    TextButton(onClick = onNavigateToConnection, shapes = rememberRemexButtonShapes(), contentPadding = ButtonDefaults.TextButtonContentPadding) { Text(stringResource(R.string.home_connect_other)) }
                }
            }
        }
    }
}

// ── Pinned sensors ──────────────────────────────────────────────────────────────────────────────

@Composable
private fun SectionHeader(@StringRes title: Int, action: (@Composable () -> Unit)? = null) {
    Row(
            modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
            verticalAlignment = Alignment.CenterVertically
    ) {
        Text(
                stringResource(title),
                style = MaterialTheme.typography.titleSmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.weight(1f)
        )
        action?.invoke()
    }
}

@Composable
private fun PinnedSensorsSection(state: HomeUiState, shape: androidx.compose.ui.graphics.Shape, onEdit: () -> Unit) {
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        SectionHeader(R.string.home_pinned_title) {
            TextButton(onClick = onEdit, enabled = state.isConnected, shapes = rememberRemexButtonShapes(), contentPadding = ButtonDefaults.TextButtonContentPadding) {
                Icon(Icons.Default.Edit, contentDescription = null, modifier = Modifier.size(18.dp))
                Spacer(Modifier.width(6.dp))
                Text(stringResource(R.string.home_pinned_edit))
            }
        }
        val tiles = HomeLogic.pinnedTiles(state.pins.pinned, state.sensors)
        val emptyText =
                when {
                    !state.isConnected -> R.string.home_pinned_waiting
                    // The PC sends no readings to a phone it doesn't recognise.
                    state.needsPairing -> R.string.pairing_needed_title
                    state.pins.pinned.isEmpty() -> R.string.home_pinned_empty
                    tiles.isEmpty() -> R.string.home_pinned_none_reporting
                    else -> null
                }
        if (emptyText != null) {
            Card(
                    modifier = Modifier.fillMaxWidth(),
                    shape = shape,
                    colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow)
            ) {
                Text(
                        stringResource(emptyText),
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        modifier = Modifier.padding(16.dp)
                )
            }
        } else {
            tiles.chunked(2).forEach { row ->
                Row(horizontalArrangement = Arrangement.spacedBy(CardShapes.CARD_SPACING_DP.dp)) {
                    row.forEach { sensor -> PinnedTile(sensor, shape, Modifier.weight(1f)) }
                    if (row.size == 1) Spacer(Modifier.weight(1f))
                }
            }
        }
    }
}

@Composable
private fun PinnedTile(sensor: TelemetrySensor, shape: androidx.compose.ui.graphics.Shape, modifier: Modifier) {
    val accent = SensorAccents.accentFor(sensor.kind, MaterialTheme.colorScheme)
    Card(
            modifier = modifier.height(88.dp),
            shape = shape,
            colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainer)
    ) {
        Column(modifier = Modifier.fillMaxSize().padding(12.dp), verticalArrangement = Arrangement.SpaceBetween) {
            Text(
                    sensor.name,
                    style = MaterialTheme.typography.labelMedium,
                    color = accent.onChip,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.background(accent.chip, RoundedCornerShape(6.dp)).padding(horizontal = 6.dp, vertical = 2.dp)
            )
            // Rolls up or down as the reading changes; still text while it holds (phase 6).
            AnimatedValueText(
                    formatSensor(sensor).text,
                    style = MaterialTheme.typography.headlineSmall,
                    color = accent.series,
                    maxLines = 1
            )
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun PinSheet(state: HomeUiState, onSetPinned: (String, Boolean) -> Unit, onDismiss: () -> Unit) {
    val haptics = rememberRemexHaptics()
    // The sheet lists what the PC reports right now, so it reads telemetry while open (Leanness K8).
    TelemetryLeaseEffect(TelemetryDemand.HOME_PIN_SHEET)
    val groups = HomeLogic.pinSheet(state.pins, state.sensors)
    ModalBottomSheet(onDismissRequest = onDismiss, sheetState = rememberBottomSheetState(initialValue = SheetValue.Hidden, enabledValues = setOf(SheetValue.Hidden, SheetValue.Expanded))) {
        Column(modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp).padding(bottom = 16.dp)) {
            Text(stringResource(R.string.home_pin_sheet_title), style = MaterialTheme.typography.titleLarge)
            Text(
                    stringResource(
                            if (state.pins.syncSupported) R.string.home_pin_sheet_body_synced else R.string.home_pin_sheet_body_local
                    ),
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.padding(top = 4.dp, bottom = 8.dp)
            )
            Column(modifier = Modifier.heightIn(max = 440.dp).verticalScroll(rememberScrollState())) {
                if (groups.isEmpty()) {
                    Text(
                            stringResource(R.string.home_pin_sheet_empty),
                            style = MaterialTheme.typography.bodyMedium,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                            modifier = Modifier.padding(vertical = 16.dp)
                    )
                }
                groups.forEach { group ->
                    Text(
                            group.label ?: stringResource(R.string.home_pin_sheet_not_reporting),
                            style = MaterialTheme.typography.labelLarge,
                            color = MaterialTheme.colorScheme.primary,
                            modifier = Modifier.padding(top = 12.dp, bottom = 4.dp)
                    )
                    group.entries.forEach { entry ->
                        // Pinned rows stay tappable even when the PC can no longer pin them, so a
                        // stale pin can always be removed.
                        val enabled = entry.pinned || entry.canPin
                        Row(
                                modifier =
                                        Modifier.fillMaxWidth()
                                                .heightIn(min = 48.dp)
                                                .toggleable(
                                                        value = entry.pinned,
                                                        enabled = enabled,
                                                        role = Role.Checkbox,
                                                        onValueChange = { pinned ->
                                                            haptics.perform(RemexHaptics.toggle(pinned))
                                                            onSetPinned(entry.name, pinned)
                                                        }
                                                ),
                                verticalAlignment = Alignment.CenterVertically
                        ) {
                            Checkbox(checked = entry.pinned, onCheckedChange = null, enabled = enabled)
                            Spacer(Modifier.width(12.dp))
                            Column(modifier = Modifier.weight(1f)) {
                                Text(
                                        entry.name,
                                        style = MaterialTheme.typography.bodyLarge,
                                        color =
                                                if (enabled) MaterialTheme.colorScheme.onSurface
                                                else MaterialTheme.colorScheme.onSurfaceVariant
                                )
                                if (!entry.canPin && !entry.pinned) {
                                    Text(
                                            stringResource(R.string.dashboard_pin_unavailable),
                                            style = MaterialTheme.typography.bodySmall,
                                            color = MaterialTheme.colorScheme.onSurfaceVariant
                                    )
                                }
                            }
                        }
                    }
                }
            }
            Button(onClick = onDismiss, modifier = Modifier.fillMaxWidth().padding(top = 12.dp), shapes = rememberRemexButtonShapes(), contentPadding = ButtonDefaults.ContentPadding) {
                Text(stringResource(R.string.button_done))
            }
        }
    }
}

// ── Open Sensors, shortcuts, recent activity ────────────────────────────────────────────────────

@Composable
private fun OpenSensorsCard(shape: androidx.compose.ui.graphics.Shape, onClick: () -> Unit) {
    val sensorsTitle = stringResource(R.string.screen_dashboard_title)
    // One end of the container transform: this card grows into the Sensors route (phase 6).
    val containerTransform = rememberContainerTransformModifier(SENSORS_CONTAINER_KEY, shape)
    Card(
            onClick = onClick,
            modifier = Modifier.fillMaxWidth().then(containerTransform),
            shape = shape,
            colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainer)
    ) {
        Row(modifier = Modifier.fillMaxWidth().padding(16.dp), verticalAlignment = Alignment.CenterVertically) {
            Icon(
                    Icons.Default.Dashboard,
                    contentDescription = null,
                    tint = MaterialTheme.colorScheme.primary,
                    modifier = Modifier.size(32.dp)
            )
            Spacer(Modifier.width(16.dp))
            Column(modifier = Modifier.weight(1f)) {
                Text(
                        stringResource(R.string.home_open_sensors_title, sensorsTitle),
                        style = MaterialTheme.typography.titleMedium,
                        color = MaterialTheme.colorScheme.onSurface
                )
                Text(
                        stringResource(R.string.home_open_sensors_body),
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant
                )
            }
            Icon(
                    Icons.AutoMirrored.Filled.KeyboardArrowRight,
                    contentDescription = null,
                    tint = MaterialTheme.colorScheme.onSurfaceVariant
            )
        }
    }
}

private data class Shortcut(val destination: NavDestination, val icon: ImageVector)

private val SHORTCUTS =
        listOf(
                Shortcut(Screen.Desktop, Icons.Default.Computer),
                Shortcut(Screen.FileTransfer, Icons.Default.FolderOpen),
                Shortcut(Screen.Routines, Icons.Default.Route),
        )

@Composable
private fun ShortcutsSection(shape: androidx.compose.ui.graphics.Shape, onOpenDestination: (NavDestination) -> Unit) {
    val haptics = rememberRemexHaptics()
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        SectionHeader(R.string.home_shortcuts_title)
        Row(horizontalArrangement = Arrangement.spacedBy(CardShapes.CARD_SPACING_DP.dp)) {
            SHORTCUTS.forEach { shortcut ->
                Card(
                        onClick = {
                            haptics.perform(RemexHapticEvent.Press)
                            onOpenDestination(shortcut.destination)
                        },
                        modifier = Modifier.weight(1f).semantics(mergeDescendants = true) {},
                        shape = shape,
                        colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainer)
                ) {
                    Column(
                            modifier = Modifier.fillMaxWidth().padding(vertical = 16.dp, horizontal = 8.dp),
                            horizontalAlignment = Alignment.CenterHorizontally,
                            verticalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        Icon(shortcut.icon, contentDescription = null, tint = MaterialTheme.colorScheme.primary)
                        Text(
                                stringResource(shortcut.destination.titleRes),
                                style = MaterialTheme.typography.labelLarge,
                                color = MaterialTheme.colorScheme.onSurface,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun RecentActivitySection(recent: List<RecentActivity>, shape: androidx.compose.ui.graphics.Shape) {
    val context = LocalContext.current
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        SectionHeader(R.string.home_recent_title)
        Card(
                modifier = Modifier.fillMaxWidth(),
                shape = shape,
                colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainer)
        ) {
            Column(modifier = Modifier.fillMaxWidth().padding(vertical = 4.dp)) {
                // Ticks once a minute, so "just now" becomes "1 minute ago" on its own instead of
                // only when something else recomposes (3.0 comb, zero-minutes-ago).
                val now = rememberMinuteClock()
                recent.forEach { item ->
                    val time = relativeTimeText(item.atMillis, now)
                    val (icon, title, status) =
                            when (item) {
                                is RecentActivity.RoutineRan ->
                                        Triple(
                                                Icons.Default.Route,
                                                item.routineName,
                                                if (item.succeeded) stringResource(R.string.home_recent_status_ran)
                                                else RoutineReasonText.history(context, item.reasonCode, item.reasonArgs)
                                        )
                                is RecentActivity.Connected ->
                                        Triple(LinkGlyph, item.pcName, stringResource(R.string.home_recent_status_connected))
                            }
                    Row(
                            modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 10.dp),
                            verticalAlignment = Alignment.CenterVertically
                    ) {
                        Icon(icon, contentDescription = null, tint = MaterialTheme.colorScheme.onSurfaceVariant)
                        Spacer(Modifier.width(16.dp))
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                    title,
                                    style = MaterialTheme.typography.bodyLarge,
                                    color = MaterialTheme.colorScheme.onSurface,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis
                            )
                            Text(
                                    stringResource(R.string.home_recent_detail, status, time),
                                    style = MaterialTheme.typography.bodySmall,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant
                            )
                        }
                    }
                }
            }
        }
    }
}

@Preview(showBackground = true)
@Composable
private fun HomeScreenPreview() {
    RemExTheme {
        HomeScreenContent(
                state = HomeUiState(),
                onQuickAction = {},
                onConnectTo = {},
                onWakePc = {},
                onSetPinned = { _, _ -> },
                onNavigateToConnection = {},
                onOpenDestination = {},
        )
    }
}
