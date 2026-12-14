package com.clindsay94.remex.ui.navigation

import androidx.activity.compose.PredictiveBackHandler
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.ExperimentalSharedTransitionApi
import androidx.compose.animation.SharedTransitionLayout
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.slideOutVertically
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.interaction.collectIsDraggedAsState
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.PagerDefaults
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.MoreHoriz
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Badge
import androidx.compose.material3.BadgedBox
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExperimentalMaterial3ExpressiveApi
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.NavigationDrawerItem
import androidx.compose.material3.NavigationDrawerItemDefaults
import androidx.compose.material3.NavigationRail
import androidx.compose.material3.NavigationRailItem
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.adaptive.currentWindowAdaptiveInfoV2
import androidx.compose.material3.adaptive.navigationsuite.ExperimentalMaterial3AdaptiveNavigationSuiteApi
import androidx.compose.material3.adaptive.navigationsuite.NavigationSuiteScaffoldDefaults
import androidx.compose.material3.adaptive.navigationsuite.NavigationSuiteType
import androidx.compose.material3.rememberBottomSheetState
import androidx.compose.material3.SheetValue
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.RectangleShape
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.tooling.preview.Preview
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.navigation.NavDestination.Companion.hasRoute
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.currentBackStackEntryAsState
import androidx.navigation.compose.rememberNavController
import androidx.navigation.toRoute
import com.clindsay94.remex.R
import com.clindsay94.remex.RemexClientManager
import com.clindsay94.remex.data.BackgroundIntensity
import com.clindsay94.remex.data.BackgroundStyles
import com.clindsay94.remex.data.SettingsManager
import com.clindsay94.remex.data.SplashStyles
import com.clindsay94.remex.ui.splash.LiveHandshakeController
import com.clindsay94.remex.ui.splash.LiveHandshakeSplash
import com.clindsay94.remex.ui.splash.rememberLiveHandshakeLensModifier
import com.clindsay94.remex.ui.screens.AboutScreen
import com.clindsay94.remex.ui.routines.RoutineEditorChrome
import com.clindsay94.remex.alerts.SensorAlertOpenRequests
import com.clindsay94.remex.ui.routines.RoutineOpenRequests
import com.clindsay94.remex.ui.routines.RoutinesScreen
import com.clindsay94.remex.ui.PairingRouteArgs
import com.clindsay94.remex.ui.PairingRouteResult
import com.clindsay94.remex.ui.screens.AppLauncherScreen
import com.clindsay94.remex.ui.screens.FileTransferScreen
import com.clindsay94.remex.ui.screens.ConnectionOpenRequests
import com.clindsay94.remex.ui.screens.ConnectionScreen
import com.clindsay94.remex.ui.screens.ConnectionStatusChip
import com.clindsay94.remex.ui.screens.ConnectionViewModel
import com.clindsay94.remex.ui.screens.ControlTabScreen
import com.clindsay94.remex.ui.screens.DashboardScreen
import com.clindsay94.remex.ui.screens.DesktopTabScreen
import com.clindsay94.remex.ui.screens.FaqScreen
import com.clindsay94.remex.ui.screens.HelpEntry
import com.clindsay94.remex.ui.screens.HelpScreen
import com.clindsay94.remex.ui.screens.PcDiagnosticsScreen
import com.clindsay94.remex.ui.screens.HomeScreen
import com.clindsay94.remex.ui.screens.QrScannerScreen
import com.clindsay94.remex.ui.screens.RemoteDesktopScreen
import com.clindsay94.remex.ui.screens.SettingsScreen
import com.clindsay94.remex.ui.screens.ShareDiagnosticsScreen
import com.clindsay94.remex.ui.screens.SplashScreen
import com.clindsay94.remex.ui.screens.TutorialScreen
import com.clindsay94.remex.ui.screens.rememberConnectPermissionGate
import com.clindsay94.remex.ui.theme.AppBackgroundLayer
import com.clindsay94.remex.ui.theme.LocalReducedMotion
import com.clindsay94.remex.ui.theme.OpaqueBackgroundRoute
import com.clindsay94.remex.ui.theme.SeeThroughBackground
import com.clindsay94.remex.ui.theme.LocalRemexRouteAnimatedScope
import com.clindsay94.remex.ui.theme.LocalRemexSharedTransitionScope
import com.clindsay94.remex.ui.theme.RemExTheme
import com.clindsay94.remex.ui.theme.RemexMotion
import com.clindsay94.remex.ui.theme.SENSORS_CONTAINER_KEY
import com.clindsay94.remex.ui.theme.rememberContainerTransformModifier
import com.clindsay94.remex.ui.theme.rememberRemexNavMotion
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch
import com.clindsay94.remex.ui.components.RemexHapticEvent
import com.clindsay94.remex.ui.components.rememberRemexHaptics
import com.clindsay94.remex.ui.theme.rememberRemexButtonShapes
import androidx.compose.material3.ButtonDefaults
import com.clindsay94.remex.ui.components.TransferOutcomeHapticsEffect
import com.clindsay94.remex.ui.components.LocalRemexUpAction
import androidx.compose.animation.ExitTransition
import androidx.compose.animation.EnterTransition

/**
 * The route owner for the four primary pager tabs (Home, Desktop, Apps, Control) — typed like every other destination
 * (RemEx-mt43). Private because it is an implementation detail of this shell: the tabs inside it
 * are pager pages, not navigation destinations.
 */
@kotlinx.serialization.Serializable
private data object PrimaryNav

// Destinations that suppress the navigation chrome (full-screen / flow screens). Class references
// rather than instances because the check runs against the back stack's NavDestination via
// hasRoute, which matches on the route class.
internal val noNavChrome: Set<kotlin.reflect.KClass<out Any>> =
        setOf(
                Screen.Splash::class,
                Screen.Tutorial::class,
                Screen.RemoteDesktop::class,
                Screen.QrScanner::class,
                // The PIN screen is a modal flow like the QR scanner: a tab tap mid-PIN abandoned it.
                PairingRoute::class,
        )

/** What finishing the tutorial does (RemEx-172ba): a replay goes back where it was opened from. */
internal enum class TutorialExit { BackToLauncher, FirstRunHome }

internal fun tutorialExit(hasScreenUnderneath: Boolean): TutorialExit =
        if (hasScreenUnderneath) TutorialExit.BackToLauncher else TutorialExit.FirstRunHome

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun AppNavigation() {
        val context = LocalContext.current
        val settingsManager = remember { SettingsManager(context) }
        val connectionViewModel: ConnectionViewModel = viewModel()
        val qrPermissionGate =
                rememberConnectPermissionGate { permanently ->
                        connectionViewModel.reportLocalNetworkRefused(permanently)
                }

        val hasCompletedOnboarding by
                settingsManager.hasCompletedOnboardingFlow.collectAsStateWithLifecycle(initialValue = null)
        // Nullable until DataStore's first emission: the Splash route decides which splash plays
        // from this value exactly once, so it must be the stored style, never the default that
        // stands in for it while loading (RemEx-8g6n0).
        val personalization by
                settingsManager.personalizationPreferencesFlow.collectAsStateWithLifecycle(initialValue = null)
        // Picked once from the first real emission, so Random stays one animation for the whole
        // launch even though recording it re-emits the preferences.
        val launchSplashStyle = remember(personalization != null) {
                personalization?.let { SplashStyles.forLaunch(it.splashStyle, it.lastRandomSplash) }
                        ?: SplashStyles.Default
        }
        val scope = rememberCoroutineScope()
        val isConnected by RemexClientManager.isConnected.collectAsStateWithLifecycle()
        // The More "New" badge shows until Routines is opened once (routines spec 1.2, R-UX-05).
        // Initial true so a cold start never flashes a badge the user already dismissed.
        val routinesOpened by settingsManager.routinesOpenedFlow.collectAsStateWithLifecycle(initialValue = true)

        // Live Handshake (RemEx-8g6n0) is an overlay ABOVE the app rather than a route: the
        // dashboard composes underneath and the portal opens into it, refracted by the lens on
        // the content layer below.
        val liveHandshake = remember { LiveHandshakeController(context.applicationContext) }
        DisposableEffect(liveHandshake) { onDispose { liveHandshake.finish() } }
        val lensModifier = rememberLiveHandshakeLensModifier(liveHandshake.lens)

        Box(modifier = Modifier.fillMaxSize()) {
                // The lens layer exists only while the splash does: no permanent layer over the
                // whole app (and so none over the remote-desktop SurfaceView).
                Box(
                        modifier = Modifier.fillMaxSize()
                                .then(if (liveHandshake.session != null) lensModifier else Modifier)
                ) {
                        AppNavigationContent(
                                hasCompletedOnboarding = if (personalization == null) null else hasCompletedOnboarding,
                                isConnected = isConnected,
                                showRoutinesBadge = !routinesOpened,
                                splashStyle = launchSplashStyle,
                                onSplashShown = { shown ->
                                        if (personalization?.splashStyle == SplashStyles.Random) {
                                                scope.launch { settingsManager.recordRandomSplash(shown) }
                                        }
                                },
                                backgroundStyle = (personalization ?: SettingsManager.PersonalizationPreferences()).backgroundStyle,
                                backgroundIntensity = (personalization ?: SettingsManager.PersonalizationPreferences()).backgroundIntensity,
                                liveHandshake = liveHandshake,
                                onQrScanned = { host, port, pin ->
                                        // Through the same permission gate as every other connect
                                        // (3.0 comb, qr-home-no-perms). Held up here, above the
                                        // routes, because the scanner pops straight back to Home
                                        // and the attempt has to outlive it while the system asks.
                                        qrPermissionGate.connect(host) {
                                                connectionViewModel.applyQrResultAndConnect(host, port, pin)
                                        }
                                },
                                dashboardScreenContent = { onNav, isVisible ->
                                        DashboardScreen(onNavigateToConnection = onNav, isVisible = isVisible)
                                },
                                homeScreenContent = { onNav, onOpenDestination, onStartStream, isPageActive ->
                                        HomeScreen(
                                                onNavigateToConnection = onNav,
                                                onOpenDestination = onOpenDestination,
                                                connectionViewModel = connectionViewModel,
                                                onStartStream = onStartStream,
                                                isPageActive = isPageActive,
                                        )
                                },
                                desktopScreenContent = { mode, onModeChange, onStartStream, onNav, isPageActive ->
                                        DesktopTabScreen(
                                                mode = mode,
                                                onModeChange = onModeChange,
                                                onStartStream = onStartStream,
                                                onNavigateToConnection = onNav,
                                                isPageActive = isPageActive,
                                        )
                                },
                                appLauncherScreenContent = { onNav ->
                                        AppLauncherScreen(onNavigateToConnection = onNav)
                                },
                                controlScreenContent = { segment, onSegmentChange, isVisible, onNav ->
                                        ControlTabScreen(
                                                segment = segment,
                                                onSegmentChange = onSegmentChange,
                                                isVisible = isVisible,
                                                onNavigateToConnection = onNav,
                                        )
                                },
                                connectionScreenContent = { onQr ->
                                        ConnectionScreen(
                                                viewModel = connectionViewModel,
                                                onNavigateToQrScanner = onQr
                                        )
                                },
                        )
                }
                liveHandshake.session?.let { session ->
                        LiveHandshakeSplash(
                                signals = session.signals,
                                lens = liveHandshake.lens,
                                continueFromSystemSplash = true,
                                onFinished = { liveHandshake.finish() },
                        )
                }
        }
}

@OptIn(
        ExperimentalMaterial3Api::class,
        ExperimentalMaterial3AdaptiveNavigationSuiteApi::class,
        ExperimentalMaterial3ExpressiveApi::class,
)
@Composable
private fun AppNavigationContent(
        hasCompletedOnboarding: Boolean?,
        isConnected: Boolean,
        splashStyle: String,
        onSplashShown: (String) -> Unit = {},
        backgroundStyle: String = BackgroundStyles.Default,
        backgroundIntensity: Float = BackgroundIntensity.DEFAULT,
        liveHandshake: LiveHandshakeController? = null,
        onQrScanned: (String, Int, String) -> Unit,
        dashboardScreenContent: @Composable (onNavigateToConnection: () -> Unit, isVisible: Boolean) -> Unit,
        homeScreenContent: HomeScreenContent,
        desktopScreenContent: DesktopScreenContent,
        appLauncherScreenContent: @Composable (onNavigateToConnection: () -> Unit) -> Unit,
        controlScreenContent: ControlScreenContent,
        connectionScreenContent: @Composable (onNavigateToQrScanner: () -> Unit) -> Unit,
        showRoutinesBadge: Boolean = false,
) {
        // Hold a blank surface while DataStore loads to avoid a white flash
        if (hasCompletedOnboarding == null) {
                Box(
                        modifier =
                                Modifier.fillMaxSize()
                                        .background(MaterialTheme.colorScheme.background)
                )
                return
        }

        val navController = rememberNavController()
        val currentBackStackEntry by navController.currentBackStackEntryAsState()
        val currentDestination = currentBackStackEntry?.destination
        // The two identity questions the whole shell asks, answered once. hasRoute matches the
        // destination's route class, which is what replaced string comparison (RemEx-mt43).
        val isAtPrimary = currentDestination?.hasRoute<PrimaryNav>() == true
        fun isOn(screen: Screen) = currentDestination?.hasRoute(screen::class) == true

        // Live Handshake's "ready": the destination past the splash has composed its first frame
        // under the overlay, so the portal has a real app to open into (RemEx-8g6n0).
        val liveSession = liveHandshake?.session
        if (liveSession != null && (isAtPrimary || isOn(Screen.Tutorial))) {
                LaunchedEffect(liveSession) {
                        withFrameNanos { }
                        liveSession.markReady()
                }
        }

        // Keep primary destinations under one route owner so connected screens do not
        // re-create route-scoped ViewModels during tab changes.
        val pagerState = rememberPagerState(pageCount = { navItems.size })
        var selectedPrimaryIndex by rememberSaveable { mutableIntStateOf(0) }
        // The Desktop tab's mode and the Control tab's segment live here, above the pager, so a
        // page the pager disposes comes back as the user left it (RemEx-wqo7a.2).
        var desktopMode by rememberSaveable { mutableStateOf(DesktopMode.Stream) }
        var controlSegment by rememberSaveable { mutableStateOf(ControlSegment.Commands) }

        val view = LocalView.current
        val haptics = rememberRemexHaptics()
        val scope = rememberCoroutineScope()

        // ─── Adaptive layout ─────────────────────────────────────────────────────
        val adaptiveInfo = currentWindowAdaptiveInfoV2()
        // NavigationBar on compact; every wider layout gets the rail (there is no drawer).
        val suiteType = NavigationSuiteScaffoldDefaults.calculateFromAdaptiveInfo(adaptiveInfo)
        // The compact Routines editor hides the NavigationBar so its floating toolbar owns the
        // bottom edge (routines spec 2.1). It is a pane inside Screen.Routines, not a route, so
        // RoutineEditorChrome says when it is up; the rail on wider layouts is unaffected.
        val routineEditorOwnsBottom =
                suiteType == NavigationSuiteType.NavigationBar &&
                        isOn(Screen.Routines) &&
                        RoutineEditorChrome.editorShowing
        val showNav =
                currentDestination != null &&
                        noNavChrome.none { currentDestination.hasRoute(it) } &&
                        !routineEditorOwnsBottom

        val layoutType = if (showNav) suiteType else NavigationSuiteType.None

        val isNavBarLayout = layoutType == NavigationSuiteType.NavigationBar

        // ─── State ───────────────────────────────────────────────────────────────
        var showExitDialog by rememberSaveable { mutableStateOf(false) }
        var showMoreSheet by remember { mutableStateOf(false) }
        val moreSheetState = rememberBottomSheetState(initialValue = SheetValue.Hidden, enabledValues = setOf(SheetValue.Hidden, SheetValue.Expanded))

        // Close more sheet on route change
        // Close the More sheet when the route changes underneath it (deep links, pairing
        // navigation) — but let the hide animation finish before unmounting (RemEx-rzzo).
        LaunchedEffect(currentDestination) {
                if (showMoreSheet) {
                        moreSheetState.hide()
                        showMoreSheet = false
                }
        }

        // A tab click slides one page in tab order, as a swipe does, however far the tabs are apart;
        // under "Remove animations" it jumps (phase 6, RemexMotion.tabScrollPlan).
        val reducedMotion = LocalReducedMotion.current
        val tabSlideSpec = MaterialTheme.motionScheme.defaultSpatialSpec<Float>()
        // The tab a click is sliding to while it is on its way: the far-jump snap settles the pager on
        // the neighbour, and that settle must not be copied back into the selection
        // (RemexMotion.settledTabSync). A drag hands the pager back to the user, so it lets go.
        var tabScrollTarget by remember { mutableStateOf<Int?>(null) }
        val pagerDragged by pagerState.interactionSource.collectIsDraggedAsState()
        LaunchedEffect(pagerDragged) {
                if (pagerDragged) tabScrollTarget = null
        }
        LaunchedEffect(isAtPrimary, selectedPrimaryIndex) {
                val target = selectedPrimaryIndex
                // Part-way counts as off the page: a tap on the page a cancelled slide stopped near
                // must still finish the move.
                val offPage = pagerState.currentPage != target || pagerState.currentPageOffsetFraction != 0f
                if (isAtPrimary && offPage) {
                        val plan = RemexMotion.tabScrollPlan(pagerState.currentPage, target, reducedMotion)
                        tabScrollTarget = target
                        try {
                                plan.snapTo?.let { pagerState.scrollToPage(it) }
                                when {
                                        plan.animate -> pagerState.animateScrollToPage(target, animationSpec = tabSlideSpec)
                                        pagerState.currentPage != target || pagerState.currentPageOffsetFraction != 0f ->
                                                if (reducedMotion) pagerState.scrollToPage(target)
                                                else pagerState.animateScrollToPage(target, animationSpec = tabSlideSpec)
                                }
                        } finally {
                                // Done, or cancelled by a drag or a newer click: let the target go so the
                                // next settle syncs, unless a newer click has already claimed it.
                                if (tabScrollTarget == target) tabScrollTarget = null
                        }
                }
        }

        LaunchedEffect(isAtPrimary, pagerState.settledPage, pagerState.isScrollInProgress, tabScrollTarget) {
                if (isAtPrimary) {
                        val sync = RemexMotion.settledTabSync(pagerState.settledPage, tabScrollTarget, pagerState.isScrollInProgress)
                        sync.select?.let { selectedPrimaryIndex = it }
                        if (sync.reached) tabScrollTarget = null
                }
        }

        // A finished batch of file transfers confirms (or rejects) under the finger wherever the user
        // is in the app, while it is in the foreground (phase 6, RemEx-wqo7a.8).
        TransferOutcomeHapticsEffect()

        // Back handler: show exit confirmation when at the primary root destination
        val isAtRoot = isAtPrimary
        // Animatable rather than a raw Float: mid-gesture the value snaps to the finger, but a
        // cancelled (or completed) gesture springs the shell home instead of jumping to identity
        // in one frame (RemEx-gblj). The graphicsLayer gates read value > 0f so the return spring
        // stays visible after the gesture itself has ended.
        val backProgress = remember { Animatable(0f) }
        val backReturnSpec = MaterialTheme.motionScheme.defaultSpatialSpec<Float>()

        PredictiveBackHandler(enabled = isAtRoot) { backEventFlow ->
                try {
                        backEventFlow.collect { event ->
                                backProgress.snapTo(event.progress)
                        }
                        showExitDialog = true
                        backProgress.animateTo(0f, backReturnSpec)
                } catch (e: CancellationException) {
                        // onBackCancelled() cancels THIS coroutine too (androidx source: it
                        // cancels both the event channel and the handler job), so the return
                        // spring must run on the composition scope that survives the gesture.
                        scope.launch { backProgress.animateTo(0f, backReturnSpec) }
                        throw e
                }
        }

        // Gated on STARTED so a pairing request that arrives while the app is backgrounded does
        // not drive navigation behind the user's back; it is handled when they come back.
        //
        // Gating ALONE would have made this worse rather than better. pairingRequired has
        // replay = 1, so re-subscribing on every foreground redelivers the last request — the app
        // would walk to the PIN screen every single time it resumed. consumePairingRequest() is
        // what makes the pair safe: handle it once, then drop it. The isConnected check below is now
        // a second line of defence rather than the only one.
        val lifecycleOwner = LocalLifecycleOwner.current
        LaunchedEffect(lifecycleOwner) {
                lifecycleOwner.repeatOnLifecycle(Lifecycle.State.STARTED) {
                        RemexClientManager.pairingRequired.collect { (host, port) ->
                                // Pairing is only meaningful when not connected. Deliberately does
                                // NOT consume: isConnected is cleared only when the native layer
                                // NOTICES the link is gone, so it can be stale-true after the phone
                                // leaves the LAN — and connect() has no already-connected early
                                // return, so a genuine request can be emitted in that state.
                                // Destroying it here would strand the user on a Connect button that
                                // does nothing until the staleness resolves. Leaving it in the
                                // replay cache is what the pre-existing guard did, and it is right:
                                // consume only where we actually acted.
                                if (RemexClientManager.isConnected.value) return@collect

                                // THROUGH THE VALIDATION, NOT AROUND IT (RemEx-ph4nw, kept by
                                // RemEx-mt43). The typed PairingRoute proves the arguments are
                                // PRESENT - it cannot prove they are USABLE. A blank host still
                                // sends the user to a pairing screen that looks operational and
                                // cannot succeed, and an out-of-range port still offers a PIN to
                                // a machine nobody asked for. These values come off
                                // pairingRequired, which the native layer emits, so they are not
                                // ours to assume well-formed - parse refuses them where the caller
                                // can still do something about it.
                                val parsed = PairingRouteArgs.parse(host, port.toString())
                                if (parsed !is PairingRouteResult.Valid) {
                                        // DELIBERATELY NOT CONSUMED. Consuming a request we then
                                        // refuse to act on would strand the user with nothing on
                                        // screen and nothing to retry; leaving it in the replay cache
                                        // is what the guard above does for the same reason. The log
                                        // line is the only place this becomes visible, so it names
                                        // both values.
                                        android.util.Log.w(
                                                "AppNavigation",
                                                "Refusing to open pairing: the host and port are not a usable route " +
                                                        "(host='$host', port=$port)."
                                        )
                                        return@collect
                                }

                                RemexClientManager.consumePairingRequest()
                                navController.navigate(PairingRoute(parsed.host, parsed.port)) {
                                        launchSingleTop = true
                                }
                        }
                }
        }

        // ─── Navigation helpers ───────────────────────────────────────────────────
        fun navigateTo(screen: Screen) {
                navController.navigate(screen) {
                        popUpTo(PrimaryNav) { saveState = true }
                        launchSingleTop = true
                        restoreState = true
                }
        }

        fun navigateToPrimary(index: Int) {
                selectedPrimaryIndex = index.coerceIn(0, navItems.lastIndex)
                if (!isAtPrimary) {
                        navController.navigate(PrimaryNav) {
                                popUpTo(PrimaryNav) { saveState = true }
                                launchSingleTop = true
                                restoreState = true
                        }
                }
        }

        /**
         * A More destination (3.0 comb, no-reselect): already on it, back to its top; something pushed
         * on top of it (FAQ, About or Share diagnostics over Help), back down to it; otherwise go there.
         * launchSingleTop alone did nothing in the first two cases.
         */
        fun reselectOrNavigateTo(screen: NavDestination) {
                when {
                        isOn(screen) -> TabReselect.emit(screen)
                        navController.popBackStack(screen, inclusive = false) -> Unit
                        else -> navigateTo(screen)
                }
        }

        fun navigateToConnection() {
                navController.navigate(Screen.Connection) {
                        popUpTo(PrimaryNav) { saveState = true }
                        launchSingleTop = true
                        restoreState = true
                }
        }

        fun onNavItemClick(screen: NavDestination) {
                haptics.perform(RemexHapticEvent.Press)
                // Object identity replaces the old route-string lookup; the pager index is the
                // position in navItems, whose order is load-bearing (see NavRoutes.kt). navItems is
                // List<PrimaryDestination> (RemEx-740mr) but `screen` here is the wider
                // NavDestination (moreItems calls this too), so indexOfFirst rather than indexOf —
                // indexOf's parameter type is PrimaryDestination and would not accept `screen`.
                val primaryIndex = navItems.indexOfFirst { it == screen }
                if (primaryIndex >= 0) {
                        // The tab already on screen: back to the top of it (3.0 comb, no-reselect).
                        // Anything still sliding takes the normal path, which finishes the move.
                        val reselect =
                                TabReselect.isPrimaryReselect(
                                        clickedIndex = primaryIndex,
                                        selectedIndex = selectedPrimaryIndex,
                                        isAtPrimary = isAtPrimary,
                                        settledPage = pagerState.settledPage,
                                        currentPage = pagerState.currentPage,
                                        pageOffsetFraction = pagerState.currentPageOffsetFraction,
                                        scrollInFlight = pagerState.isScrollInProgress || tabScrollTarget != null,
                                )
                        if (reselect) TabReselect.emit(screen) else navigateToPrimary(primaryIndex)
                } else {
                        reselectOrNavigateTo(screen)
                }
        }

        // A routine notification's Open / "See what happened" (RemEx-pp0rt.6): go to Routines,
        // which consumes the request and shows the run. Never over the splash or the tutorial,
        // which navigate onward themselves; the key on currentDestination retries once they have.
        val pendingRoutineOpen by RoutineOpenRequests.pending.collectAsStateWithLifecycle()
        LaunchedEffect(pendingRoutineOpen, currentDestination) {
                if (pendingRoutineOpen == null || currentDestination == null) return@LaunchedEffect
                if (isOn(Screen.Splash) || isOn(Screen.Tutorial) || isOn(Screen.Routines)) return@LaunchedEffect
                navigateTo(Screen.Routines)
        }

        // A PC alert notification's tap (RemEx-pp4cm.12): open Sensors, where the alert's sensor lives.
        // Same guard as the routine open above: never over the splash or the tutorial, which navigate
        // onward themselves; the key on currentDestination retries once they have.
        val pendingSensorAlertOpen by SensorAlertOpenRequests.pending.collectAsStateWithLifecycle()
        LaunchedEffect(pendingSensorAlertOpen, currentDestination) {
                if (!pendingSensorAlertOpen || currentDestination == null) return@LaunchedEffect
                if (isOn(Screen.Splash) || isOn(Screen.Tutorial)) return@LaunchedEffect
                SensorAlertOpenRequests.consume()
                if (!isOn(Screen.Dashboard)) navigateTo(Screen.Dashboard)
        }

        // "Open PCs" from the share target with nothing paired (RemEx-172ba). Same guard as above.
        val pendingPcsOpen by ConnectionOpenRequests.openPcs.collectAsStateWithLifecycle()
        LaunchedEffect(pendingPcsOpen, currentDestination) {
                if (!pendingPcsOpen || currentDestination == null) return@LaunchedEffect
                if (isOn(Screen.Splash) || isOn(Screen.Tutorial)) return@LaunchedEffect
                if (!ConnectionOpenRequests.consumeOpenPcs()) return@LaunchedEffect
                // Nothing is paired when the share target sends someone here, so Add a PC is next.
                ConnectionOpenRequests.requestAddPc()
                if (!isOn(Screen.Connection)) navigateTo(Screen.Connection)
        }

        // The app background (RemEx-pp4cm.17): one layer behind the whole shell, not one per screen.
        // Nothing is composed for None. The splash and the remote desktop stream cover it with
        // opaque content, as do the QR scanner and pairing, so an animated style stops drawing while any
        // of them is up.
        val backgroundVisible = BackgroundStyles.isVisible(backgroundStyle)
        AppBackgroundLayer(
                style = backgroundStyle,
                intensity = backgroundIntensity,
                covered = isOn(Screen.Splash) || isOn(Screen.RemoteDesktop) || isOn(Screen.QrScanner) ||
                        currentDestination?.hasRoute(PairingRoute::class) == true,
        )

        // ─── Adaptive layout shell ────────────────────────────────────────────────
        if (isNavBarLayout || !showNav) {
                // ── Compact (phone) or full-screen routes: Scaffold-style with bottom
                // NavigationBar ──
                Column(
                        modifier = Modifier
                                .fillMaxSize()
                                .graphicsLayer {
                                        if (backProgress.value > 0f) {
                                                scaleX = 1.0f - (backProgress.value * 0.08f)
                                                scaleY = 1.0f - (backProgress.value * 0.08f)
                                                translationX = backProgress.value * 48f * view.context.resources.displayMetrics.density
                                                alpha = 1.0f - (backProgress.value * 0.2f)
                                        }
                                }
                ) {
                        Box(modifier = Modifier.weight(1f)) {
                                RemexNavHost(
                                        navController = navController,
                                        seeThroughBackground = backgroundVisible,
                                        hasCompletedOnboarding = hasCompletedOnboarding,
                                        splashStyle = splashStyle,
                                        onSplashShown = onSplashShown,
                                        onQrScanned = onQrScanned,
                                        dashboardScreenContent = dashboardScreenContent,
                                        homeScreenContent = homeScreenContent,
                                        desktopScreenContent = desktopScreenContent,
                                        appLauncherScreenContent = appLauncherScreenContent,
                                        controlScreenContent = controlScreenContent,
                                        connectionScreenContent = connectionScreenContent,
                                        desktopMode = desktopMode,
                                        onDesktopModeChange = { desktopMode = it },
                                        controlSegment = controlSegment,
                                        onControlSegmentChange = { controlSegment = it },
                                        onOpenDestination = { onNavItemClick(it) },
                                        onNavigateToConnection = { navigateToConnection() },
                                        onSelectPrimaryPage = { selectedPrimaryIndex = it },
                                        // Always the hoisted pager, even while a no-chrome route
                                        // (the stream) covers it: nulling it mid-exit swapped the
                                        // fading Desktop tab for Home and flashed it.
                                        pagerState = pagerState,
                                        onLiveHandshakeStart = liveHandshake?.let { it::start },
                                        modifier = Modifier.fillMaxSize(),
                                )
                        }

                        // M3: NavigationBar slides in from bottom when nav routes are active
                        AnimatedVisibility(
                                visible = showNav,
                                enter =
                                        slideInVertically(
                                                animationSpec =
                                                        MaterialTheme.motionScheme.defaultSpatialSpec(),
                                        ) { it } +
                                                fadeIn(MaterialTheme.motionScheme.defaultEffectsSpec()),
                                exit =
                                        slideOutVertically(
                                                animationSpec =
                                                        MaterialTheme.motionScheme.fastSpatialSpec(),
                                        ) { it } +
                                                fadeOut(MaterialTheme.motionScheme.fastEffectsSpec()),
                        ) {
                                NavigationBar {
                                        // The four primary tabs: Home, Desktop, Apps, Control
                                        navItems.forEachIndexed { index, screen ->
                                                val isSelected =
                                                        isAtPrimary && selectedPrimaryIndex == index
                                                val showDisconnectedBadge =
                                                        screen == Screen.Home && !isConnected
                                                val disconnectedLabel =
                                                        stringResource(
                                                                R.string.status_disconnected
                                                        )
                                                NavigationBarItem(
                                                        selected = isSelected,
                                                        onClick = { onNavItemClick(screen) },
                                                        // ON THE ITEM, NOT THE ICON (3.0 comb,
                                                        // badge-state-cleared): with a label showing,
                                                        // NavigationBarItem wraps the icon in
                                                        // clearAndSetSemantics, which silently dropped
                                                        // the "Disconnected" state TalkBack was meant to
                                                        // hear (8d9k). Only while the badge shows.
                                                        modifier =
                                                                Modifier.semantics {
                                                                        if (showDisconnectedBadge) {
                                                                                stateDescription =
                                                                                        disconnectedLabel
                                                                        }
                                                                },
                                                        icon = {
                                                                // A single BadgedBox keeps the icon identity
                                                                // stable; the badge scales+fades in and out
                                                                // (RemEx-pgzk).
                                                                BadgedBox(
                                                                        badge = {
                                                                                androidx.compose.animation.AnimatedVisibility(
                                                                                        visible = showDisconnectedBadge,
                                                                                        enter = scaleIn(
                                                                                                MaterialTheme.motionScheme
                                                                                                        .fastSpatialSpec()
                                                                                        ) + fadeIn(
                                                                                                MaterialTheme.motionScheme
                                                                                                        .fastEffectsSpec()
                                                                                        ),
                                                                                        exit = scaleOut(
                                                                                                MaterialTheme.motionScheme
                                                                                                        .fastSpatialSpec()
                                                                                        ) + fadeOut(
                                                                                                MaterialTheme.motionScheme
                                                                                                        .fastEffectsSpec()
                                                                                        ),
                                                                                ) {
                                                                                        Badge()
                                                                                }
                                                                        },
                                                                ) {
                                                                        Icon(
                                                                                imageVector =
                                                                                        screen.icon,
                                                                                contentDescription =
                                                                                        stringResource(
                                                                                                screen.titleRes
                                                                                        ),
                                                                        )
                                                                }
                                                        },
                                                        label = {
                                                                Text(
                                                                        stringResource(
                                                                                screen.titleRes
                                                                        )
                                                                )
                                                        },
                                                        // One-word labels, always shown
                                                        // (refresh spec, Navigation).
                                                        alwaysShowLabel = true,
                                                        )
                                        }

                                        // "More" item — opens the overflow bottom sheet
                                        val moreSelected = moreItems.any { isOn(it) }
                                        val moreNewLabel = stringResource(R.string.routines_badge_new)
                                        NavigationBarItem(
                                                selected = moreSelected,
                                                onClick = {
                                                        haptics.perform(RemexHapticEvent.Press)
                                                        showMoreSheet = true
                                                },
                                                // On the item for the same reason as the tabs': the
                                                // icon's own semantics are cleared under a label.
                                                modifier =
                                                        Modifier.semantics {
                                                                if (showRoutinesBadge) stateDescription = moreNewLabel
                                                        },
                                                icon = {
                                                        // "New" until Routines is opened once, with
                                                        // the disconnected badge's motion (spec M14).
                                                        NewBadgedIcon(
                                                                show = showRoutinesBadge,
                                                                imageVector = Icons.Default.MoreHoriz,
                                                                contentDescription =
                                                                        stringResource(
                                                                                R.string
                                                                                        .nav_more_label
                                                                        ),
                                                        )
                                                },
                                                label = {
                                                        Text(
                                                                stringResource(
                                                                        R.string.nav_more_label
                                                                )
                                                        )
                                                },
                                                alwaysShowLabel = true,
                                        )
                                }
                        }
                }
        } else {
                // ── Medium / Expanded (tablet, foldable): NavigationRail ──
                Row(
                        modifier = Modifier
                                .fillMaxSize()
                                .graphicsLayer {
                                        if (backProgress.value > 0f) {
                                                scaleX = 1.0f - (backProgress.value * 0.08f)
                                                scaleY = 1.0f - (backProgress.value * 0.08f)
                                                translationX = backProgress.value * 48f * view.context.resources.displayMetrics.density
                                                alpha = 1.0f - (backProgress.value * 0.2f)
                                        }
                                }
                ) {
                        // M3: NavigationRail slides in from start
                        AnimatedVisibility(
                                visible = showNav,
                                enter =
                                        slideInHorizontally(
                                                animationSpec =
                                                        MaterialTheme.motionScheme.defaultSpatialSpec(),
                                        ) { -it } +
                                                fadeIn(MaterialTheme.motionScheme.defaultEffectsSpec()),
                                exit =
                                        slideOutHorizontally(
                                                animationSpec =
                                                        MaterialTheme.motionScheme.fastSpatialSpec(),
                                        ) { -it } +
                                                fadeOut(MaterialTheme.motionScheme.fastEffectsSpec()),
                        ) {
                                NavigationRail(
                                        containerColor =
                                                MaterialTheme.colorScheme.surfaceContainerLow,
                                ) {
                                        Spacer(modifier = Modifier.height(16.dp))

                                        // Primary items — top of rail
                                        navItems.forEachIndexed { index, screen ->
                                                val showDisconnectedBadge =
                                                        screen == Screen.Home && !isConnected
                                                val disconnectedLabel =
                                                        stringResource(
                                                                R.string.status_disconnected
                                                        )
                                                NavigationRailItem(
                                                        selected =
                                                                isAtPrimary &&
                                                                        selectedPrimaryIndex ==
                                                                                index,
                                                        onClick = { onNavItemClick(screen) },
                                                        // On the item, not the icon: the rail clears the
                                                        // icon's semantics under a label too (3.0 comb,
                                                        // badge-state-cleared).
                                                        modifier =
                                                                Modifier.semantics {
                                                                        if (showDisconnectedBadge) {
                                                                                stateDescription =
                                                                                        disconnectedLabel
                                                                        }
                                                                },
                                                        icon = {
                                                                // A single BadgedBox keeps the icon identity
                                                                // stable; the badge scales+fades in and out
                                                                // (RemEx-pgzk).
                                                                BadgedBox(
                                                                        badge = {
                                                                                androidx.compose.animation.AnimatedVisibility(
                                                                                        visible = showDisconnectedBadge,
                                                                                        enter = scaleIn(
                                                                                                MaterialTheme.motionScheme
                                                                                                        .fastSpatialSpec()
                                                                                        ) + fadeIn(
                                                                                                MaterialTheme.motionScheme
                                                                                                        .fastEffectsSpec()
                                                                                        ),
                                                                                        exit = scaleOut(
                                                                                                MaterialTheme.motionScheme
                                                                                                        .fastSpatialSpec()
                                                                                        ) + fadeOut(
                                                                                                MaterialTheme.motionScheme
                                                                                                        .fastEffectsSpec()
                                                                                        ),
                                                                                ) {
                                                                                        Badge()
                                                                                }
                                                                        },
                                                                ) {
                                                                        Icon(
                                                                                imageVector =
                                                                                        screen.icon,
                                                                                contentDescription =
                                                                                        stringResource(
                                                                                                screen.titleRes
                                                                                        ),
                                                                        )
                                                                }
                                                        },
                                                        label = {
                                                                Text(
                                                                        stringResource(
                                                                                screen.titleRes
                                                                        )
                                                                )
                                                        },
                                                        alwaysShowLabel = true,
                                                )
                                        }

                                        Spacer(modifier = Modifier.weight(1f))

                                        // M3: Divider separates primary from overflow destinations
                                        HorizontalDivider(
                                                modifier =
                                                        Modifier.width(40.dp)
                                                                .padding(vertical = 8.dp),
                                                color = MaterialTheme.colorScheme.outlineVariant,
                                        )

                                        // Overflow items — bottom of rail
                                        moreItems.forEach { screen ->
                                                val railNewLabel = stringResource(R.string.routines_badge_new)
                                                val railShowNew = showRoutinesBadge && screen == Screen.Routines
                                                NavigationRailItem(
                                                        selected = isOn(screen),
                                                        onClick = { onNavItemClick(screen) },
                                                        modifier =
                                                                Modifier.semantics {
                                                                        if (railShowNew) stateDescription = railNewLabel
                                                                },
                                                        icon = {
                                                                NewBadgedIcon(
                                                                        show = showRoutinesBadge && screen == Screen.Routines,
                                                                        imageVector = screen.icon,
                                                                        contentDescription =
                                                                                stringResource(
                                                                                        screen.titleRes
                                                                                ),
                                                                )
                                                        },
                                                        label = {
                                                                Text(
                                                                        stringResource(
                                                                                screen.titleRes
                                                                        )
                                                                )
                                                        },
                                                        alwaysShowLabel = true,
                                                )
                                        }

                                        Spacer(modifier = Modifier.height(16.dp))
                                }
                        }

                        Box(modifier = Modifier.weight(1f)) {
                                RemexNavHost(
                                        navController = navController,
                                        seeThroughBackground = backgroundVisible,
                                        hasCompletedOnboarding = hasCompletedOnboarding,
                                        splashStyle = splashStyle,
                                        onSplashShown = onSplashShown,
                                        onQrScanned = onQrScanned,
                                        dashboardScreenContent = dashboardScreenContent,
                                        homeScreenContent = homeScreenContent,
                                        desktopScreenContent = desktopScreenContent,
                                        appLauncherScreenContent = appLauncherScreenContent,
                                        controlScreenContent = controlScreenContent,
                                        connectionScreenContent = connectionScreenContent,
                                        desktopMode = desktopMode,
                                        onDesktopModeChange = { desktopMode = it },
                                        controlSegment = controlSegment,
                                        onControlSegmentChange = { controlSegment = it },
                                        onOpenDestination = { onNavItemClick(it) },
                                        onNavigateToConnection = { navigateToConnection() },
                                        onSelectPrimaryPage = { selectedPrimaryIndex = it },
                                        // Always the hoisted pager, even while a no-chrome route
                                        // (the stream) covers it: nulling it mid-exit swapped the
                                        // fading Desktop tab for Home and flashed it.
                                        pagerState = pagerState,
                                        onLiveHandshakeStart = liveHandshake?.let { it::start },
                                        modifier = Modifier.fillMaxSize(),
                                        moreItemsAreTopLevel = showNav,
                                )

                                if (showNav) {
                                        ConnectionStatusChip(
                                                isConnected = isConnected,
                                                modifier =
                                                        Modifier.align(Alignment.TopCenter)
                                                                .statusBarsPadding()
                                                                .padding(top = 4.dp),
                                        )
                                }
                        }
                }
        }

        // ─── More — ModalBottomSheet (compact/phone only) ────────────────────────
        if (showMoreSheet && isNavBarLayout) {
                ModalBottomSheet(
                        onDismissRequest = { showMoreSheet = false },
                        sheetState = moreSheetState,
                        containerColor = MaterialTheme.colorScheme.surfaceContainerLow,
                ) {
                        Text(
                                text = stringResource(R.string.nav_more_label),
                                style = MaterialTheme.typography.titleSmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                                modifier = Modifier.padding(start = 28.dp, bottom = 4.dp),
                        )
                        moreItems.forEach { screen ->
                                val newLabel = stringResource(R.string.routines_badge_new)
                                val showNew = showRoutinesBadge && screen == Screen.Routines
                                NavigationDrawerItem(
                                        label = { Text(stringResource(screen.titleRes)) },
                                        icon = { Icon(screen.icon, contentDescription = null) },
                                        badge =
                                                if (showNew) {
                                                        { Badge { Text(newLabel) } }
                                                } else {
                                                        null
                                                },
                                        selected = isOn(screen),
                                        onClick = {
                                                haptics.perform(RemexHapticEvent.Press)
                                                // Navigate only after the hide animation
                                                // completes so the sheet slides out instead of
                                                // being destroyed mid-animation (RemEx-rzzo).
                                                scope
                                                        .launch { moreSheetState.hide() }
                                                        .invokeOnCompletion { cause ->
                                                                if (!moreSheetState.isVisible)
                                                                        showMoreSheet = false
                                                                // Only navigate when the hide ran
                                                                // to completion — a preempted hide
                                                                // (double-tap race) must not fire
                                                                // a stale navigation.
                                                                if (cause == null)
                                                                        reselectOrNavigateTo(screen)
                                                        }
                                        },
                                        modifier =
                                                Modifier.padding(
                                                        NavigationDrawerItemDefaults.ItemPadding
                                                ),
                                )
                        }
                        Spacer(modifier = Modifier.navigationBarsPadding())
                        Spacer(modifier = Modifier.height(8.dp))
                }
        }

        // ─── Exit confirmation dialog ─────────────────────────────────────────────
        if (showExitDialog) {
                val exitContext = LocalContext.current
                AlertDialog(
                        onDismissRequest = { showExitDialog = false },
                        title = { Text(stringResource(R.string.exit_dialog_title)) },
                        text = { Text(stringResource(R.string.exit_dialog_message)) },
                        confirmButton = {
                                Button(
                                        onClick = {
                                                showExitDialog = false
                                                (exitContext as? android.app.Activity)?.finish()
                                        },
                                        shapes = rememberRemexButtonShapes(),
                                        contentPadding = ButtonDefaults.ContentPadding
                                ) { Text(stringResource(R.string.button_exit)) }
                        },
                        dismissButton = {
                                TextButton(onClick = { showExitDialog = false }, shapes = rememberRemexButtonShapes(), contentPadding = ButtonDefaults.TextButtonContentPadding) {
                                        Text(stringResource(R.string.button_cancel))
                                }
                        },
                )
        }
}

// ─── NavHost ─────────────────────────────────────────────────────────────────

/** Routes that rise from the bottom edge over the screen they were opened from (QR scanner, pairing). */
private fun androidx.navigation.NavBackStackEntry.isModalRoute(): Boolean =
        destination.hasRoute<Screen.QrScanner>() || destination.hasRoute<PairingRoute>()

@OptIn(ExperimentalFoundationApi::class, ExperimentalMaterial3ExpressiveApi::class, ExperimentalSharedTransitionApi::class)
@Composable
private fun RemexNavHost(
        navController: androidx.navigation.NavHostController,
        /** True while an app background is showing: screens paint transparent so it shows between cards. */
        seeThroughBackground: Boolean,
        hasCompletedOnboarding: Boolean,
        splashStyle: String,
        onSplashShown: (String) -> Unit = {},
        onQrScanned: (String, Int, String) -> Unit,
        dashboardScreenContent: @Composable ((() -> Unit), Boolean) -> Unit,
        homeScreenContent: HomeScreenContent,
        desktopScreenContent: DesktopScreenContent,
        appLauncherScreenContent: @Composable (() -> Unit) -> Unit,
        controlScreenContent: ControlScreenContent,
        connectionScreenContent: @Composable (() -> Unit) -> Unit,
        desktopMode: DesktopMode,
        onDesktopModeChange: (DesktopMode) -> Unit,
        controlSegment: ControlSegment,
        onControlSegmentChange: (ControlSegment) -> Unit,
        onOpenDestination: (NavDestination) -> Unit,
        onNavigateToConnection: () -> Unit,
        onSelectPrimaryPage: (Int) -> Unit,
        pagerState: androidx.compose.foundation.pager.PagerState? = null,
        onLiveHandshakeStart: (() -> Unit)? = null,
        modifier: Modifier = Modifier,
        /** The rail shows the More destinations as top-level items, so they get no Up arrow there. */
        moreItemsAreTopLevel: Boolean = false,
) {
        // The Up arrow for routes pushed over the tabs (3.0 comb, no-up-arrow). Guarded on there being
        // something underneath: a double tap must not pop the tabs themselves and leave a blank screen.
        val popUp: () -> Unit = {
                if (navController.previousBackStackEntry != null) navController.popBackStack()
        }
        // The More destinations are pushed over the tabs on a phone, but top-level rail items wider up.
        val moreUp: (() -> Unit)? = if (moreItemsAreTopLevel) null else popUp
        // NavHost's transition lambdas are NOT @Composable, so the transitions are built here in
        // composable scope (from MaterialTheme.motionScheme, collapsing to None under "Remove
        // animations") and closed over (phase 6, RemexNavMotion).
        val motion = rememberRemexNavMotion()
        // The shared-transition scope is what lets Home's Open Sensors card grow into the Sensors
        // route (a container transform). It draws its overlay over the NavHost with drawWithContent,
        // not a graphicsLayer, so the stream route's SurfaceView is not put under a layer.
        SeeThroughBackground(active = seeThroughBackground) {
        SharedTransitionLayout(modifier = modifier) {
        CompositionLocalProvider(LocalRemexSharedTransitionScope provides this) {
        NavHost(
                navController = navController,
                // Always start at splash, and it plays on every fresh open of the app, including
                // a relaunch while Android still has the process cached (Connor, 2026-10-02; this
                // reverses the per-process skip from RemEx-4j8ls P1-9, which read as "the splash
                // sometimes doesn't play"). A config-change recreation never replays it: the
                // restored back stack is already past Splash, so this composable isn't reached.
                startDestination = Screen.Splash,
                // Shared-axis X for every route on top of the tabs (Sensors, Files, Routines,
                // Settings, Connection, ...): forward comes in from the end side, Back reverses it.
                // A modal route (QR scanner, pairing) rises over the screen it opened from instead,
                // so that screen holds still underneath rather than sliding sideways, and is already
                // there when a predictive back gesture pulls the modal down (RemEx-wqo7a.8).
                enterTransition = { motion.enter },
                exitTransition = {
                        if (targetState.isModalRoute()) ExitTransition.KeepUntilTransitionsFinished else motion.exit
                },
                popEnterTransition = {
                        if (initialState.isModalRoute()) EnterTransition.None else motion.popEnter
                },
                popExitTransition = { motion.popExit },
        ) {
                composable<Screen.Splash>(
                        enterTransition = { motion.fadeIn },
                        exitTransition = { motion.fadeOut },
                ) {
                        fun goPastSplash() {
                                onSelectPrimaryPage(0)
                                navController.navigate(
                                        if (hasCompletedOnboarding) PrimaryNav
                                        else Screen.Tutorial as Any
                                ) {
                                        popUpTo(Screen.Splash) { inclusive = true }
                                        launchSingleTop = true
                                }
                        }
                        LaunchedEffect(Unit) { onSplashShown(splashStyle) }
                        OpaqueBackgroundRoute {
                        if (splashStyle == SplashStyles.LiveHandshake && onLiveHandshakeStart != null) {
                                // Live Handshake plays as an overlay above the app (RemEx-8g6n0):
                                // move on at once so the destination composes underneath and is
                                // what the portal opens into.
                                LaunchedEffect(Unit) {
                                        onLiveHandshakeStart()
                                        goPastSplash()
                                }
                        } else {
                                // A repeated onFinished is harmless: goPastSplash navigates with
                                // launchSingleTop and pops Splash inclusively.
                                SplashScreen(
                                        splashStyle = splashStyle,
                                        onFinished = { goPastSplash() },
                                )
                        }
                        }
                }

                composable<Screen.Tutorial>(
                        enterTransition = { motion.fadeIn },
                        exitTransition = { motion.fadeOut },
                ) {
                        TutorialScreen(
                                onFinished = {
                                        // A replay returns to the screen it was opened from (Help);
                                        // first run has nothing underneath, so it lands on Home.
                                        when (tutorialExit(navController.previousBackStackEntry != null)) {
                                                TutorialExit.BackToLauncher -> navController.popBackStack()
                                                TutorialExit.FirstRunHome -> {
                                                        onSelectPrimaryPage(0)
                                                        navController.navigate(PrimaryNav) {
                                                                popUpTo(Screen.Tutorial) { inclusive = true }
                                                                launchSingleTop = true
                                                        }
                                                }
                                        }
                                },
                        )
                }

                composable<PrimaryNav> {
                        // "Start streaming" on the Desktop tab: the full-screen stream route on top
                        // of the tabs, so Back comes straight back to Desktop (RemEx-wqo7a.2).
                        val onStartStream: () -> Unit = {
                                navController.navigate(Screen.RemoteDesktop) { launchSingleTop = true }
                        }
                        // Home's Open Sensors card is one end of a container transform.
                        CompositionLocalProvider(LocalRemexRouteAnimatedScope provides this) {
                        if (pagerState != null) {
                                PrimaryDestinationsPager(
                                        pagerState = pagerState,
                                        homeScreenContent = homeScreenContent,
                                        desktopScreenContent = desktopScreenContent,
                                        appLauncherScreenContent = appLauncherScreenContent,
                                        controlScreenContent = controlScreenContent,
                                        desktopMode = desktopMode,
                                        onDesktopModeChange = onDesktopModeChange,
                                        controlSegment = controlSegment,
                                        onControlSegmentChange = onControlSegmentChange,
                                        onOpenDestination = onOpenDestination,
                                        onStartStream = onStartStream,
                                        onNavigateToConnection = onNavigateToConnection,
                                        modifier = Modifier.fillMaxSize(),
                                )
                        } else {
                                // No pager here (single-pane fallback) - Home is the only content
                                // on screen.
                                homeScreenContent({ onNavigateToConnection() }, onOpenDestination, onStartStream, true)
                        }
                        }
                }

                // The full Sensors canvas: its own route now that Home is the first tab. Always
                // visible while it is the current route, so it always parses telemetry here.
                composable<Screen.Dashboard> {
                        // The other end of Home's Open Sensors container transform: opened from
                        // that card, the card grows into this screen; Back shrinks it home again.
                        CompositionLocalProvider(
                                LocalRemexRouteAnimatedScope provides this,
                                LocalRemexUpAction provides moreUp,
                        ) {
                                Box(
                                        modifier =
                                                Modifier.fillMaxSize()
                                                        .then(
                                                                rememberContainerTransformModifier(
                                                                        SENSORS_CONTAINER_KEY,
                                                                        RectangleShape,
                                                                )
                                                        )
                                ) {
                                        dashboardScreenContent({ onNavigateToConnection() }, true)
                                }
                        }
                }

                composable<Screen.Connection> {
                        CompositionLocalProvider(LocalRemexUpAction provides moreUp) {
                                connectionScreenContent { navController.navigate(Screen.QrScanner) }
                        }
                }

                composable<Screen.QrScanner>(
                        // QR scanner enters from bottom — modal feel. Back sends it down the way it
                        // came, so the predictive back gesture drags it toward the bottom edge.
                        enterTransition = { motion.modalEnter },
                        exitTransition = { motion.modalExit },
                        popExitTransition = { motion.modalExit },
                ) {
                        // A full-screen modal rising over the previous screen: opaque, so that
                        // screen never shows through it (RemEx-pp4cm.17).
                        OpaqueBackgroundRoute {
                        QrScannerScreen(
                                onScanned = { host, port, pin ->
                                        onQrScanned(host, port, pin)
                                        onSelectPrimaryPage(0)
                                        navController.navigate(PrimaryNav) {
                                                popUpTo(PrimaryNav) { inclusive = true }
                                                launchSingleTop = true
                                        }
                                },
                                onBack = { navController.popBackStack() },
                        )
                        }
                }

                composable<PairingRoute>(
                        // No navArgument block and no `?: ""` / `?: 5005` reads: the typed route
                        // carries its arguments, so the silent fallbacks RemEx-667p refused cannot
                        // be reintroduced by a missing one (RemEx-mt43).
                        enterTransition = { motion.modalEnter },
                        exitTransition = { motion.modalExit },
                        popExitTransition = { motion.modalExit },
                ) { backStackEntry ->
                        val pairing = backStackEntry.toRoute<PairingRoute>()
                        OpaqueBackgroundRoute {
                        com.clindsay94.remex.ui.screens.PairingScreen(
                                host = pairing.host,
                                port = pairing.port,
                                onPairSuccess = {
                                        navController.popBackStack()
                                        // Attempt auto connect again after successful pairing
                                        RemexClientManager.toggleConnection()
                                },
                                onCancel = {
                                        navController.popBackStack()
                                }
                        )
                        }
                }

                composable<Screen.RemoteDesktop>(
                        // Full-screen immersive — pure crossfade, no spatial motion: the SurfaceView
                        // is never slid or scaled (docs/REGRESSION-GUARDS.md, remote desktop UI).
                        enterTransition = { motion.fadeIn },
                        exitTransition = { motion.fadeOut },
                        popEnterTransition = { motion.fadeIn },
                        popExitTransition = { motion.fadeOut },
                ) {
                        // Opened only by the Desktop tab's "Start streaming", so it starts the
                        // stream itself rather than asking for Start a second time (RemEx-wqo7a.2).
                        // The route scope is for the live peek's poster only, never the SurfaceView.
                        CompositionLocalProvider(LocalRemexRouteAnimatedScope provides this) {
                                OpaqueBackgroundRoute { RemoteDesktopScreen(startStreamingOnOpen = true) }
                        }
                }

                composable<Screen.Settings> {
                        CompositionLocalProvider(LocalRemexUpAction provides moreUp) { SettingsScreen() }
                }

                composable<Screen.Help> {
                        CompositionLocalProvider(LocalRemexUpAction provides moreUp) {
                                HelpScreen(
                                        onOpen = { entry ->
                                                val target =
                                                        when (entry) {
                                                                HelpEntry.FAQ -> Screen.Faq
                                                                HelpEntry.PC_LOGS -> Screen.PcDiagnostics
                                                                HelpEntry.SHARE_DIAGNOSTICS -> Screen.ShareDiagnostics
                                                                HelpEntry.REPLAY_TUTORIAL -> Screen.Tutorial
                                                                HelpEntry.ABOUT -> Screen.About
                                                        }
                                                navController.navigate(target) { launchSingleTop = true }
                                        },
                                )
                        }
                }

                // Help's pages below are always pushed from Help, so always an Up arrow, rail or not.
                composable<Screen.Faq> {
                        CompositionLocalProvider(LocalRemexUpAction provides popUp) { FaqScreen() }
                }

                composable<Screen.PcDiagnostics> {
                        CompositionLocalProvider(LocalRemexUpAction provides popUp) {
                                PcDiagnosticsScreen(onNavigateToConnection = { onNavigateToConnection() })
                        }
                }

                composable<Screen.ShareDiagnostics> {
                        CompositionLocalProvider(LocalRemexUpAction provides popUp) { ShareDiagnosticsScreen() }
                }

                composable<Screen.About> {
                        CompositionLocalProvider(LocalRemexUpAction provides popUp) { AboutScreen() }
                }

                composable<Screen.FileTransfer> {
                    CompositionLocalProvider(LocalRemexUpAction provides moreUp) {
                        FileTransferScreen(onNavigateToConnection = { onNavigateToConnection() })
                    }
                }

                // Routines (RemEx-pp0rt.6): list, gallery, editor, history and run detail are panes
                // of one list-detail scaffold inside this destination (routines spec 2.1).
                composable<Screen.Routines> {
                        CompositionLocalProvider(LocalRemexUpAction provides moreUp) {
                                RoutinesScreen(onNavigateToConnection = { onNavigateToConnection() })
                        }
                }
        }
        }
        }
        }
}

/**
 * An icon with the "New" dot (routines spec 1.3, M14): the same scale + fade as the disconnected
 * badge. TalkBack hears "New" from the navigation item that holds it, not from here: the bar and the
 * rail clear an icon's semantics when the item has a label (3.0 comb, badge-state-cleared).
 */
@Composable
private fun NewBadgedIcon(show: Boolean, imageVector: androidx.compose.ui.graphics.vector.ImageVector, contentDescription: String) {
        BadgedBox(
                badge = {
                        androidx.compose.animation.AnimatedVisibility(
                                visible = show,
                                enter = scaleIn(MaterialTheme.motionScheme.fastSpatialSpec()) + fadeIn(MaterialTheme.motionScheme.fastEffectsSpec()),
                                exit = scaleOut(MaterialTheme.motionScheme.fastSpatialSpec()) + fadeOut(MaterialTheme.motionScheme.fastEffectsSpec()),
                        ) {
                                Badge()
                        }
                },
        ) {
                Icon(imageVector = imageVector, contentDescription = contentDescription)
        }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun PrimaryDestinationsPager(
        pagerState: androidx.compose.foundation.pager.PagerState,
        homeScreenContent: HomeScreenContent,
        desktopScreenContent: DesktopScreenContent,
        appLauncherScreenContent: @Composable (() -> Unit) -> Unit,
        controlScreenContent: ControlScreenContent,
        desktopMode: DesktopMode,
        onDesktopModeChange: (DesktopMode) -> Unit,
        controlSegment: ControlSegment,
        onControlSegmentChange: (ControlSegment) -> Unit,
        onOpenDestination: (NavDestination) -> Unit,
        onStartStream: () -> Unit,
        onNavigateToConnection: () -> Unit,
        modifier: Modifier = Modifier,
) {
        HorizontalPager(
                state = pagerState,
                modifier = modifier,
                beyondViewportPageCount = 0,
                // A swipe settles on the same motion-scheme spring a tab click slides with (phase 6).
                flingBehavior =
                        PagerDefaults.flingBehavior(
                                state = pagerState,
                                snapAnimationSpec = MaterialTheme.motionScheme.defaultSpatialSpec(),
                        ),
                // No tab swipe while the Desktop tab is in Trackpad mode: every drag there is meant
                // for the PC's pointer (RemEx-wqo7a.2). Keyed on the SETTLED page, so a swipe that
                // is on its way into Desktop is never cut off halfway; the tabs still change from
                // the navigation bar, which scrolls the pager programmatically.
                userScrollEnabled =
                        !pagerTrackpadOwnsSwipes(
                                settledDestination = navItems[pagerState.settledPage],
                                desktopMode = desktopMode,
                        ),
        ) { page ->
                // Expression-bodied local fun, not a 'when' statement: a 'when' whose result is
                // discarded (the old shape here) is *not* required to be exhaustive by the Kotlin
                // compiler even over a sealed type — that is exactly how a fifth navItem used to
                // compile and crash on first swipe (RemEx-740mr). Making the 'when' the expression
                // body of a function turns a missing branch into a hard compile error instead: add a
                // PrimaryDestination without wiring a page here and this function fails to compile.
                // No 'else' branch — that would silently re-admit the runtime fallback this replaces.
                val isPageActive = page == pagerState.currentPage && !pagerState.isScrollInProgress
                @Composable
                fun renderPage(destination: PrimaryDestination): Unit =
                        when (destination) {
                                Screen.Home ->
                                        homeScreenContent(
                                                { onNavigateToConnection() },
                                                onOpenDestination,
                                                onStartStream,
                                                isPageActive,
                                        )
                                Screen.Desktop ->
                                        desktopScreenContent(
                                                desktopMode,
                                                onDesktopModeChange,
                                                onStartStream,
                                                { onNavigateToConnection() },
                                                isPageActive,
                                        )
                                Screen.AppLauncher ->
                                        appLauncherScreenContent { onNavigateToConnection() }
                                Screen.Control ->
                                        controlScreenContent(
                                                controlSegment,
                                                onControlSegmentChange,
                                                isPageActive,
                                                { onNavigateToConnection() },
                                        )
                        }
                renderPage(navItems[page])
        }
}

/**
 * Home tab: (onNavigateToConnection, onOpenDestination, onStartStream, isPageActive). Home opens
 * Sensors, Desktop, Files and Routines, and its live peek starts the stream.
 */
private typealias HomeScreenContent =
        @Composable (() -> Unit, (NavDestination) -> Unit, () -> Unit, Boolean) -> Unit

/** Desktop tab: (mode, onModeChange, onStartStream, onNavigateToConnection, isPageActive). */
private typealias DesktopScreenContent =
        @Composable (DesktopMode, (DesktopMode) -> Unit, () -> Unit, () -> Unit, Boolean) -> Unit

/** Control tab: (segment, onSegmentChange, isVisible, onNavigateToConnection). */
private typealias ControlScreenContent =
        @Composable (ControlSegment, (ControlSegment) -> Unit, Boolean, () -> Unit) -> Unit

/**
 * Whether the trackpad, not the pager, owns horizontal drags (RemEx-wqo7a.2): only while the
 * pager has settled on the Desktop tab and that tab is in Trackpad mode. Stream mode has no
 * gestures of its own (the stream is a separate full-screen route), so it keeps tab swipes.
 */
internal fun pagerTrackpadOwnsSwipes(
        settledDestination: PrimaryDestination,
        desktopMode: DesktopMode,
): Boolean = settledDestination == Screen.Desktop && desktopMode == DesktopMode.Trackpad

// ─── Previews ─────────────────────────────────────────────────────────────────

@OptIn(ExperimentalMaterial3Api::class, ExperimentalMaterial3AdaptiveNavigationSuiteApi::class)
@Preview(showBackground = true)
@Composable
private fun AppNavigationPreview() {
        RemExTheme {
                AppNavigationContent(
                        hasCompletedOnboarding = true,
                        isConnected = true,
                        splashStyle = SplashStyles.Default,
                        onQrScanned = { _, _, _ -> },
                        dashboardScreenContent = { _, _ -> Box(Modifier.fillMaxSize()) },
                        homeScreenContent = { _, _, _, _ -> Box(Modifier.fillMaxSize()) },
                        desktopScreenContent = { _, _, _, _, _ -> Box(Modifier.fillMaxSize()) },
                        appLauncherScreenContent = { Box(Modifier.fillMaxSize()) },
                        controlScreenContent = { _, _, _, _ -> Box(Modifier.fillMaxSize()) },
                        connectionScreenContent = { Box(Modifier.fillMaxSize()) },
                )
        }
}

@OptIn(ExperimentalMaterial3Api::class, ExperimentalMaterial3AdaptiveNavigationSuiteApi::class)
@Preview(showBackground = true)
@Composable
private fun AppNavigationDisconnectedPreview() {
        RemExTheme {
                AppNavigationContent(
                        hasCompletedOnboarding = true,
                        isConnected = false,
                        splashStyle = SplashStyles.Default,
                        onQrScanned = { _, _, _ -> },
                        dashboardScreenContent = { _, _ -> Box(Modifier.fillMaxSize()) },
                        homeScreenContent = { _, _, _, _ -> Box(Modifier.fillMaxSize()) },
                        desktopScreenContent = { _, _, _, _, _ -> Box(Modifier.fillMaxSize()) },
                        appLauncherScreenContent = { Box(Modifier.fillMaxSize()) },
                        controlScreenContent = { _, _, _, _ -> Box(Modifier.fillMaxSize()) },
                        connectionScreenContent = { Box(Modifier.fillMaxSize()) },
                )
        }
}
