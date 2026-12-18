package com.clindsay94.remex.data

import android.content.Context
import androidx.datastore.core.DataStore
import androidx.datastore.preferences.core.MutablePreferences
import androidx.datastore.preferences.core.Preferences
import androidx.datastore.preferences.core.booleanPreferencesKey
import androidx.datastore.preferences.core.edit
import androidx.datastore.preferences.core.floatPreferencesKey
import androidx.datastore.preferences.core.intPreferencesKey
import androidx.datastore.preferences.core.longPreferencesKey
import androidx.datastore.preferences.core.stringPreferencesKey
import androidx.datastore.preferences.core.stringSetPreferencesKey
import androidx.datastore.preferences.preferencesDataStore
import com.clindsay94.remex.screenmirror.MirrorPreset
import com.clindsay94.remex.ui.screens.DashboardShapes
import com.clindsay94.remex.ui.screens.sensors.GridWidth
import com.clindsay94.remex.ui.theme.AppFonts
import com.clindsay94.remex.ui.theme.CardShapes
import java.util.UUID
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.map

val Context.dataStore: DataStore<Preferences> by preferencesDataStore(name = "settings")

class SettingsManager(val context: Context) {

        companion object {
                /**
                 * Which MAC Wake-on-LAN should use for the PC currently selected (RemEx-263f).
                 *
                 * **A MANUAL MAC IS ONLY PREFERRED FOR THE PC IT WAS ENTERED FOR.** The MAC,
                 * broadcast address and subnet are stored once, globally, while tap-to-connect on a
                 * Known PC changes only the host - so a MAC typed for PC A was still broadcast after
                 * switching to PC B. That wakes the wrong machine, and it does so silently: nothing on
                 * the phone looks wrong, and the machine that woke is not the one being looked at. The
                 * typed-address path at least showed a MAC field to notice; tap-to-connect shows none.
                 *
                 * **A BLANK [manualHost] STILL PREFERS THE MANUAL MAC, DELIBERATELY.** That is the
                 * pre-RemEx-263f data of anyone upgrading, and the alternative - treating unknown as
                 * mismatched - would silently discard a MAC someone set on purpose for a different NIC
                 * or a router quirk, which the manual slot exists to respect. Those installs heal the
                 * next time settings are saved, since the host is recorded in the same edit.
                 */
                internal fun resolveMacAddress(
                        manual: String,
                        manualHost: String,
                        hostReported: String,
                        currentHost: String,
                ): String {
                        val manualAppliesHere =
                                manual.isNotBlank() &&
                                        (manualHost.isBlank() || manualHost == currentHost)
                        return if (manualAppliesHere) manual else hostReported
                }

                /**
                 * The MAC the address form's field should show for [host] (RemEx-pp4cm.3).
                 *
                 * The form used to prefill the raw stored MAC whatever host it was pointed at, so a
                 * Known PCs card connect that changed the host to PC B left PC A's MAC in the field,
                 * and the next manual Connect saved it as PC B's. Wake on PC B then woke PC A. This is
                 * [resolveMacAddress] with no host-reported fallback: the field only ever holds a MAC
                 * someone typed, and only for the PC it was typed for.
                 */
                internal fun macInputFor(manual: String, manualHost: String, host: String): String =
                        resolveMacAddress(
                                manual = manual,
                                manualHost = manualHost.trim(),
                                hostReported = "",
                                currentHost = host.trim(),
                        )

                /** The address form's write: host, port and the Wake-on-LAN fields it shows. */
                internal fun writeConnectionSettings(
                        preferences: MutablePreferences,
                        host: String,
                        port: Int,
                        mac: String,
                        broadcast: String,
                        subnetMask: String,
                ) {
                        writeConnectionHost(preferences, host, port)
                        preferences[MAC_KEY] = mac
                        // Recorded in the same edit as the host it belongs to (RemEx-263f).
                        preferences[MAC_MANUAL_HOST_KEY] = host
                        preferences[BROADCAST_IP_KEY] = broadcast
                        preferences[SUBNET_MASK_KEY] = subnetMask
                }

                /**
                 * A connect that only picks a PC (see [saveConnectionHost]): host and port, and
                 * nothing that belongs to Wake-on-LAN.
                 */
                internal fun writeConnectionHost(preferences: MutablePreferences, host: String, port: Int) {
                        preferences[HOST_KEY] = host
                        preferences[PORT_KEY] = port
                }

                val HOST_KEY = stringPreferencesKey("host")
                val PORT_KEY = intPreferencesKey("port")
                val MAC_KEY = stringPreferencesKey("mac_address")
                // The MAC the HOST reported in host_info, kept apart from the one the user typed
                // so auto-discovery can never overwrite a manual entry (RemEx-izuj).
                val HOST_MAC_KEY = stringPreferencesKey("host_mac_address")
                // The host the MANUAL mac was entered for (RemEx-263f). MAC, broadcast and subnet
                // are stored globally, but tap-to-connect on a Known PC changes only the host - so a
                // manual MAC entered for PC A was still being broadcast after switching to PC B,
                // silently waking the wrong machine with nothing on screen to notice.
                val MAC_MANUAL_HOST_KEY = stringPreferencesKey("mac_manual_host")
                val BROADCAST_IP_KEY = stringPreferencesKey("broadcast_ip")
                val SUBNET_MASK_KEY = stringPreferencesKey("subnet_mask")

                val DESKTOP_QUALITY_KEY = intPreferencesKey("desktop_quality")
                val DESKTOP_TARGET_FPS_KEY = intPreferencesKey("desktop_target_fps")
                val DESKTOP_SCALE_KEY = floatPreferencesKey("desktop_scale")
                // Which named quality preset (Unlimited/Smooth & Sharp/Balanced/Data Saver/Custom)
                // last produced the quality/fps/scale trio above. See DesktopPreset (RemEx-vj31).
                val DESKTOP_PRESET_KEY = stringPreferencesKey("desktop_preset")
                val DESKTOP_UNLIMITED_WARNING_SHOWN_KEY =
                        booleanPreferencesKey("desktop_unlimited_warning_shown")
                val DESKTOP_DIRECT_TOUCH_KEY = booleanPreferencesKey("desktop_direct_touch")
                // Opt-in host adaptive capture scale (DesktopConfig.AdaptiveScale), default off.
                val DESKTOP_ADAPTIVE_SCALE_KEY = booleanPreferencesKey("desktop_adaptive_scale")
                val DESKTOP_POINTER_SPEED_KEY = floatPreferencesKey("desktop_pointer_speed")
                val DESKTOP_CURSOR_SCALE_KEY = floatPreferencesKey("desktop_cursor_scale")
                // Persisted display-target selection token: "" (primary/default), "virtual"
                // (both screens combined), or "monitorkey:<persistentDisplayKey>" for a specific
                // monitor. NOT "monitor:<displayId>" - that was the pre-RemEx-ynur format and is
                // session-scoped, so it silently resolved to a different physical screen after a
                // replug. Old values are deliberately left unrecognised so they fall through to the
                // primary display rather than being reinterpreted.
                val DESKTOP_DISPLAY_TARGET_KEY = stringPreferencesKey("desktop_display_target")
                val VERTICAL_SCROLL_SENSITIVITY_KEY =
                        floatPreferencesKey("vertical_scroll_sensitivity")
                val HORIZONTAL_SCROLL_SENSITIVITY_KEY =
                        floatPreferencesKey("horizontal_scroll_sensitivity")
                val HAS_COMPLETED_ONBOARDING_KEY = booleanPreferencesKey("has_completed_onboarding")
                val SPLASH_STYLE_KEY = stringPreferencesKey("splash_style")
                // The animation the Random splash played last launch, so it is never repeated back to back.
                val SPLASH_LAST_RANDOM_KEY = stringPreferencesKey("splash_last_random")
                // One-time move of every upgrading user onto Live Handshake (RemEx-8g6n0);
                // see SplashStyles. Set by the migration AND by every personalization save, so a
                // style chosen after the update is never migrated.
                val SPLASH_STYLE_MIGRATED_V3_KEY = booleanPreferencesKey("splash_style_migrated_v3")
                // App background (RemEx-pp4cm.17). Absent for every existing user, which reads as
                // BackgroundStyles.None, so an upgrade changes nothing on screen.
                val BACKGROUND_STYLE_KEY = stringPreferencesKey("background_style")
                val BACKGROUND_INTENSITY_KEY = floatPreferencesKey("background_intensity")
                val CLIENT_ID_KEY = stringPreferencesKey("client_id")

                // How often (seconds) the home-screen widgets actively poll the PC for fresh
                // telemetry while connected. Drives the in-process poll loop in WidgetDataCache.
                val WIDGET_TELEMETRY_POLL_SECONDS_KEY =
                        intPreferencesKey("widget_telemetry_poll_seconds")
                const val WIDGET_TELEMETRY_POLL_DEFAULT = 30
                const val WIDGET_TELEMETRY_POLL_MIN = 10
                const val WIDGET_TELEMETRY_POLL_MAX = 600

                val HOME_LAYOUT_JSON_KEY = stringPreferencesKey("home_layout_json")
                val HOME_ENABLED_CARDS_JSON_KEY = stringPreferencesKey("home_enabled_cards_json")

                val THEME_MODE_KEY = stringPreferencesKey("theme_mode")
                val THEME_PALETTE_KEY = stringPreferencesKey("theme_palette")
                val THEME_STYLE_KEY = stringPreferencesKey("theme_style")
                val FONT_FAMILY_KEY = stringPreferencesKey("font_family")
                val FONT_SCALE_KEY = floatPreferencesKey("font_scale")
                val CARD_CORNER_RADIUS_KEY = intPreferencesKey("card_corner_radius")
                val CARD_OPACITY_KEY = floatPreferencesKey("card_opacity")
                val PC_CARD_SHAPE_PRESET_KEY = floatPreferencesKey("pc_card_shape_preset_v2")
                val TELEMETRY_CARD_SHAPE_PRESET_KEY =
                        floatPreferencesKey("telemetry_card_shape_preset_v2")
                val APP_LAUNCHER_CARD_SHAPE_PRESET_KEY =
                        floatPreferencesKey("app_launcher_card_shape_preset_v2")
                val TASK_MANAGER_CARD_SHAPE_PRESET_KEY =
                        floatPreferencesKey("task_manager_card_shape_preset_v2")
                val REMOTE_DESKTOP_CARD_SHAPE_PRESET_KEY =
                        floatPreferencesKey("remote_desktop_card_shape_preset_v2")
                val REMOTE_CONTROL_CARD_SHAPE_PRESET_KEY =
                        floatPreferencesKey("remote_control_card_shape_preset_v2")
                // One-time non-destructive migration off the universal clover default (decision #5).
                val SHAPE_DEFAULTS_MIGRATED_V2_KEY = booleanPreferencesKey("shape_defaults_migrated_v2")
                // A SEPARATE key, deliberately not a reuse of V2. V2 has already run on every
                // existing install, so adding the five non-home buckets to its list would
                // migrate new installs only and leave everyone else on the clover - the two
                // populations would silently disagree about the default (RemEx-nkdv).
                val SHAPE_DEFAULTS_MIGRATED_V3_KEY = booleanPreferencesKey("shape_defaults_migrated_v3")
                // Per-CATEGORY shape overrides (RemEx-mycn). One key per DashboardShapes
                // .CardCategory, all defaulting to INHERIT so an untouched install resolves
                // exactly as before and no migration is needed.
                val CATEGORY_SHAPE_PRESET_KEYS: Map<DashboardShapes.CardCategory, androidx.datastore.preferences.core.Preferences.Key<Float>> =
                        DashboardShapes.CardCategory.entries.associateWith { category ->
                                floatPreferencesKey("category_shape_preset_" + category.name.lowercase())
                        }
                // First-run Home Base coach marks: true once the user has seen or dismissed the
                // dashboard coaching overlay. Reset re-arms it as first-run (RemEx-km0i.10).
                val DASHBOARD_COACH_SEEN_KEY = booleanPreferencesKey("dashboard_coach_seen")
                // "Alerts from your PC" (RemEx-pp4cm.12): whether the PC's sensor alerts show as notifications.
                // On unless switched off. Not exported: it is how this phone behaves, not a layout to carry over.
                val PC_ALERTS_ENABLED_KEY = booleanPreferencesKey("pc_alerts_enabled")
                // Home's "your PC is back" pulse and buzz (RemEx-d1od5). On unless switched off; this phone only, not synced.
                val ARRIVAL_MOMENTS_ENABLED_KEY = booleanPreferencesKey("arrival_moments_enabled")

                /** Sensors grid column count: 0 = Auto, else 2, 3 or 4 (RemEx-pp4cm.16). */
                val SENSOR_GRID_COLUMNS_KEY = intPreferencesKey("sensor_grid_columns")

                internal fun readSensorGridWidth(preferences: Preferences): GridWidth =
                        GridWidth.fromStored(preferences[SENSOR_GRID_COLUMNS_KEY])

                internal fun writeSensorGridWidth(preferences: MutablePreferences, width: GridWidth) {
                        preferences[SENSOR_GRID_COLUMNS_KEY] = width.stored
                }
                // Routines first-visit coach marks (routines spec 5.3) and the More "New" badge that
                // shows until Routines is first opened (spec 1.2, R-UX-05). RemEx-pp0rt.6.
                val ROUTINES_COACH_SEEN_KEY = booleanPreferencesKey("routines_coach_seen")
                val ROUTINES_OPENED_KEY = booleanPreferencesKey("routines_opened")
                val FILES_COACH_SEEN_KEY = booleanPreferencesKey("files_coach_seen")
                val THEME_SEED_COLOR_KEY = stringPreferencesKey("theme_seed_color")
                val THEME_SEED_CHROMA_KEY = floatPreferencesKey("theme_seed_chroma")
                val THEME_CONTRAST_KEY = floatPreferencesKey("theme_contrast")
                // Material You wallpaper-based color (API 31+); on by default (RemEx-9429).
                val DYNAMIC_COLOR_KEY = booleanPreferencesKey("dynamic_color")

                val MOUSE_FAB_X_KEY = floatPreferencesKey("mouse_fab_x")
                val MOUSE_FAB_Y_KEY = floatPreferencesKey("mouse_fab_y")

                /**
                 * Shared Android folder URIs designated to be exposed when Android hosting is
                 * available.
                 */
                val SHARED_FOLDER_URIS_KEY = stringSetPreferencesKey("shared_folder_uris")

                /** Single SAF tree URI granting full-device browse to consenting paired PCs (2.1). */
                val FULL_BROWSE_ROOT_URI_KEY = stringPreferencesKey("full_browse_root_uri")

                /**
                 * Sentinel value indicating the host address has not been configured by the user.
                 */
                const val DEFAULT_HOST_PLACEHOLDER = ""

                /** The background write [saveBackground] makes, kept pure so a round trip is unit-testable. */
                internal fun writeBackground(preferences: MutablePreferences, style: String, intensity: Float) {
                        preferences[BACKGROUND_STYLE_KEY] = BackgroundStyles.effective(style)
                        preferences[BACKGROUND_INTENSITY_KEY] = BackgroundIntensity.clamp(intensity)
                }

                /**
                 * One DataStore snapshot read as [PersonalizationPreferences]: a stored value wins, and a
                 * missing one falls back to the same default the data class carries (ThemeDefaults for the
                 * colours, RemEx-wqo7a.3). A phone that has saved its personalization before (a stored
                 * palette) fills its gaps from [ThemeDefaults.Legacy] instead, so an upgrade never changes
                 * colours the user already had. Pure, so both reads are unit-testable without a Context.
                 */
                internal fun personalizationFrom(preferences: Preferences): PersonalizationPreferences {
                        val savedBefore = preferences[THEME_PALETTE_KEY] != null
                        return PersonalizationPreferences(
                                        themeMode = preferences[THEME_MODE_KEY]
                                                ?: if (savedBefore) ThemeDefaults.Legacy.THEME_MODE else ThemeDefaults.THEME_MODE,
                                        themePalette = preferences[THEME_PALETTE_KEY] ?: ThemeDefaults.THEME_PALETTE,
                                        themeStyle = preferences[THEME_STYLE_KEY]
                                                ?: if (savedBefore) ThemeDefaults.Legacy.THEME_STYLE else ThemeDefaults.THEME_STYLE,
                                        themeSeedColor = preferences[THEME_SEED_COLOR_KEY]
                                                ?: if (savedBefore) ThemeDefaults.Legacy.THEME_SEED_COLOR else ThemeDefaults.THEME_SEED_COLOR,
                                        themeSeedChroma = preferences[THEME_SEED_CHROMA_KEY]
                                                ?: if (savedBefore) ThemeDefaults.Legacy.THEME_SEED_CHROMA else ThemeDefaults.THEME_SEED_CHROMA,
                                        themeContrast = preferences[THEME_CONTRAST_KEY]
                                                ?: if (savedBefore) ThemeDefaults.Legacy.THEME_CONTRAST else ThemeDefaults.THEME_CONTRAST,
                                        dynamicColor = preferences[DYNAMIC_COLOR_KEY]
                                                ?: if (savedBefore) ThemeDefaults.Legacy.DYNAMIC_COLOR else ThemeDefaults.DYNAMIC_COLOR,
                                        fontFamily = AppFonts.canonicalKey(preferences[FONT_FAMILY_KEY] ?: "default"),
                                        fontScale = preferences[FONT_SCALE_KEY] ?: 1.0f,
                                        cardCornerRadius = preferences[CARD_CORNER_RADIUS_KEY] ?: CardShapes.DEFAULT_CORNER_RADIUS_DP,
                                        cardOpacity = preferences[CARD_OPACITY_KEY] ?: 1.0f,
                                        pcCardShapePreset = preferences[PC_CARD_SHAPE_PRESET_KEY] ?: DashboardShapes.SHAPE_PRESET_INHERIT,
                                        telemetryCardShapePreset =
                                                preferences[TELEMETRY_CARD_SHAPE_PRESET_KEY] ?: DashboardShapes.SHAPE_PRESET_INHERIT,
                                        appLauncherCardShapePreset =
                                                preferences[APP_LAUNCHER_CARD_SHAPE_PRESET_KEY] ?: DashboardShapes.SHAPE_PRESET_INHERIT,
                                        taskManagerCardShapePreset =
                                                preferences[TASK_MANAGER_CARD_SHAPE_PRESET_KEY] ?: DashboardShapes.SHAPE_PRESET_INHERIT,
                                        remoteDesktopCardShapePreset = preferences[REMOTE_DESKTOP_CARD_SHAPE_PRESET_KEY] ?: DashboardShapes.SHAPE_PRESET_INHERIT,
                                        remoteControlCardShapePreset = preferences[REMOTE_CONTROL_CARD_SHAPE_PRESET_KEY] ?: DashboardShapes.SHAPE_PRESET_INHERIT,
                                        splashStyle = SplashStyles.effective(
                                                preferences[SPLASH_STYLE_KEY],
                                                preferences[SPLASH_STYLE_MIGRATED_V3_KEY] == true,
                                        ),
                                        lastRandomSplash = preferences[SPLASH_LAST_RANDOM_KEY],
                                        backgroundStyle = BackgroundStyles.effective(preferences[BACKGROUND_STYLE_KEY]),
                                        backgroundIntensity =
                                                preferences[BACKGROUND_INTENSITY_KEY]?.let(BackgroundIntensity::clamp)
                                                        ?: BackgroundIntensity.DEFAULT,
                                )
                }
        }

        data class ConnectionPreferences(
                val host: String = DEFAULT_HOST_PLACEHOLDER,
                val port: Int = 5005,
                val macAddress: String = "",
                /** The host [macAddress] was typed for; blank on data from before RemEx-263f. */
                val macManualHost: String = "",
                val broadcastIp: String = "255.255.255.255",
                val subnetMask: String = "255.255.255.0"
        )

        data class RemoteDesktopPreferences(
                val quality: Int = 95,
                val targetFps: Int = 120,
                val scale: Float = 0.5f,
                val directTouch: Boolean = false,
                val pointerSpeed: Float = 1.0f,
                val verticalScrollSensitivity: Float = 1.0f,
                val horizontalScrollSensitivity: Float = 1.0f,
                val cursorScale: Float = 1.0f,
                val displayTarget: String = "",
                val preset: String = "smooth_sharp",
                val adaptiveScale: Boolean = false
        )

        data class PersonalizationPreferences(
                // First-run colours are the RemEx default scheme; see ThemeDefaults (RemEx-wqo7a.3).
                val themeMode: String = ThemeDefaults.THEME_MODE,
                val themePalette: String = ThemeDefaults.THEME_PALETTE,
                val themeStyle: String = ThemeDefaults.THEME_STYLE,
                val themeSeedColor: String = ThemeDefaults.THEME_SEED_COLOR,
                val themeSeedChroma: Float = ThemeDefaults.THEME_SEED_CHROMA,
                val themeContrast: Float = ThemeDefaults.THEME_CONTRAST,
                val dynamicColor: Boolean = ThemeDefaults.DYNAMIC_COLOR,
                val fontFamily: String = "default",
                val fontScale: Float = 1.0f,
                val cardCornerRadius: Int = CardShapes.DEFAULT_CORNER_RADIUS_DP,
                val cardOpacity: Float = 1.0f,
                val pcCardShapePreset: Float = DashboardShapes.SHAPE_PRESET_INHERIT,
                val telemetryCardShapePreset: Float = DashboardShapes.SHAPE_PRESET_INHERIT,
                val appLauncherCardShapePreset: Float = DashboardShapes.SHAPE_PRESET_INHERIT,
                val taskManagerCardShapePreset: Float = DashboardShapes.SHAPE_PRESET_INHERIT,
                val remoteDesktopCardShapePreset: Float = DashboardShapes.SHAPE_PRESET_INHERIT,
                val remoteControlCardShapePreset: Float = DashboardShapes.SHAPE_PRESET_INHERIT,
                val splashStyle: String = SplashStyles.Default,
                /** What the Random splash played last launch; read in the same snapshot as [splashStyle]. */
                val lastRandomSplash: String? = null,
                /** One of [BackgroundStyles.All]; [BackgroundStyles.None] until the user picks one. */
                val backgroundStyle: String = BackgroundStyles.Default,
                val backgroundIntensity: Float = BackgroundIntensity.DEFAULT
        )

        val appLauncherCardShapePresetFlow: Flow<Float> =
                context.dataStore.data.map { preferences ->
                        preferences[APP_LAUNCHER_CARD_SHAPE_PRESET_KEY] ?: DashboardShapes.SHAPE_PRESET_INHERIT
                }

        val taskManagerCardShapePresetFlow: Flow<Float> =
                context.dataStore.data.map { preferences ->
                        preferences[TASK_MANAGER_CARD_SHAPE_PRESET_KEY] ?: DashboardShapes.SHAPE_PRESET_INHERIT
                }

        val remoteDesktopCardShapePresetFlow: Flow<Float> =
                context.dataStore.data.map { preferences ->
                        preferences[REMOTE_DESKTOP_CARD_SHAPE_PRESET_KEY] ?: DashboardShapes.SHAPE_PRESET_INHERIT
                }

        val remoteControlCardShapePresetFlow: Flow<Float> =
                context.dataStore.data.map { preferences ->
                        preferences[REMOTE_CONTROL_CARD_SHAPE_PRESET_KEY] ?: DashboardShapes.SHAPE_PRESET_INHERIT
                }

        val mouseFabXFlow: Flow<Float> =
                context.dataStore.data.map { preferences ->
                        preferences[MOUSE_FAB_X_KEY] ?: Float.NaN
                }

        val mouseFabYFlow: Flow<Float> =
                context.dataStore.data.map { preferences ->
                        preferences[MOUSE_FAB_Y_KEY] ?: Float.NaN
                }

        // Typed as Flow<Boolean?> so that collectAsStateWithLifecycle(initialValue = null) can distinguish
        // "DataStore hasn't loaded yet" (null initial) from the actual persisted value.
        // The flow itself always emits non-null Boolean.
        val hasCompletedOnboardingFlow: Flow<Boolean?> =
                context.dataStore.data.map { preferences ->
                        preferences[HAS_COMPLETED_ONBOARDING_KEY] ?: false
                }

        /** Whether the PC's sensor alerts are shown as notifications on this phone; true until switched off (RemEx-pp4cm.12). */
        val pcAlertsEnabledFlow: Flow<Boolean> =
                context.dataStore.data.map { preferences ->
                        preferences[PC_ALERTS_ENABLED_KEY] ?: true
                }

        /** How many columns the Sensors grid has; Auto until the user picks one (RemEx-pp4cm.16). */
        val sensorGridWidthFlow: Flow<GridWidth> =
                context.dataStore.data.map { preferences -> readSensorGridWidth(preferences) }

        suspend fun setSensorGridWidth(width: GridWidth) {
                context.dataStore.edit { writeSensorGridWidth(it, width) }
        }

        suspend fun setPcAlertsEnabled(enabled: Boolean) {
                context.dataStore.edit { it[PC_ALERTS_ENABLED_KEY] = enabled }
        }

        /** Whether Home pulses the PC card and buzzes when the PC comes back after a while; true until switched off. */
        val arrivalMomentsEnabledFlow: Flow<Boolean> =
                context.dataStore.data.map { preferences ->
                        preferences[ARRIVAL_MOMENTS_ENABLED_KEY] ?: true
                }

        suspend fun setArrivalMomentsEnabled(enabled: Boolean) {
                context.dataStore.edit { it[ARRIVAL_MOMENTS_ENABLED_KEY] = enabled }
        }

        // First-run Home Base coach marks; false (unseen) until markDashboardCoachSeen (RemEx-km0i.10).
        val dashboardCoachSeenFlow: Flow<Boolean> =
                context.dataStore.data.map { preferences ->
                        preferences[DASHBOARD_COACH_SEEN_KEY] ?: false
                }

        /** Routines coach marks seen; false until [markRoutinesCoachSeen] (routines spec 5.3). */
        val routinesCoachSeenFlow: Flow<Boolean> =
                context.dataStore.data.map { preferences ->
                        preferences[ROUTINES_COACH_SEEN_KEY] ?: false
                }

        /** Files screen first-visit coach marks seen; false until [setFilesCoachSeen]. */
        val filesCoachSeenFlow: Flow<Boolean> =
                context.dataStore.data.map { preferences ->
                        preferences[FILES_COACH_SEEN_KEY] ?: false
                }

        /** Routines opened at least once; the More "New" badge shows while this is false (R-UX-05). */
        val routinesOpenedFlow: Flow<Boolean> =
                context.dataStore.data.map { preferences ->
                        preferences[ROUTINES_OPENED_KEY] ?: false
                }

        val hostFlow: Flow<String> =
                context.dataStore.data.map { preferences ->
                        preferences[HOST_KEY] ?: DEFAULT_HOST_PLACEHOLDER
                }

        val portFlow: Flow<Int> =
                context.dataStore.data.map { preferences -> preferences[PORT_KEY] ?: 5005 }

        /**
         * The MAC to wake: what the user typed if they typed one, otherwise what the host told us.
         *
         * MANUAL WINS BY DESIGN (RemEx-izuj). Wake-on-LAN was already built end to end and still
         * needed the one setup step a non-technical user cannot do - reading their PC's MAC off a
         * screen and typing it in. The host now reports it, so the common case needs no entry at
         * all; but a user who has deliberately set one (a different NIC, a router quirk) keeps it.
         *
         * Existing consumers - the Wake-on-LAN card and the quick-settings tile - read this flow, so
         * they inherit the prefill without a UI change.
         */
        val macAddressFlow: Flow<String> =
                context.dataStore.data.map { preferences ->
                        resolveMacAddress(
                                manual = preferences[MAC_KEY] ?: "",
                                manualHost = preferences[MAC_MANUAL_HOST_KEY] ?: "",
                                hostReported = preferences[HOST_MAC_KEY] ?: "",
                                currentHost = preferences[HOST_KEY] ?: "",
                        )
                }

        val broadcastIpFlow: Flow<String> =
                context.dataStore.data.map { preferences ->
                        preferences[BROADCAST_IP_KEY] ?: "255.255.255.255"
                }

        // Removed individual unused flows (subnetMaskFlow, desktopQualityFlow, etc.)
        // as they are covered by connectionPreferencesFlow and remoteDesktopPreferencesFlow.

        val widgetTelemetryPollSecondsFlow: Flow<Int> =
                context.dataStore.data.map { preferences ->
                        (preferences[WIDGET_TELEMETRY_POLL_SECONDS_KEY]
                                        ?: WIDGET_TELEMETRY_POLL_DEFAULT)
                                .coerceIn(WIDGET_TELEMETRY_POLL_MIN, WIDGET_TELEMETRY_POLL_MAX)
                }

        val homeLayoutJsonFlow: Flow<String> =
                context.dataStore.data.map { preferences ->
                        preferences[HOME_LAYOUT_JSON_KEY] ?: ""
                }

        val homeEnabledCardsJsonFlow: Flow<String> =
                context.dataStore.data.map { preferences ->
                        // "" when never saved, so a saved "[]" (Clear all) reads as empty rather
                        // than as "use the defaults" (phase 3 review R4).
                        preferences[HOME_ENABLED_CARDS_JSON_KEY] ?: ""
                }

        val themeModeFlow: Flow<String> =
                context.dataStore.data.map { preferences ->
                        preferences[THEME_MODE_KEY] ?: ThemeDefaults.THEME_MODE
                }

        val themePaletteFlow: Flow<String> =
                context.dataStore.data.map { preferences ->
                        preferences[THEME_PALETTE_KEY] ?: ThemeDefaults.THEME_PALETTE
                }

        val themeSeedColorFlow: Flow<String> =
                context.dataStore.data.map { preferences ->
                        preferences[THEME_SEED_COLOR_KEY] ?: ThemeDefaults.THEME_SEED_COLOR
                }

        val fontScaleFlow: Flow<Float> =
                context.dataStore.data.map { preferences -> preferences[FONT_SCALE_KEY] ?: 1.0f }

        val fontFamilyFlow: Flow<String> =
                context.dataStore.data.map { preferences ->
                        AppFonts.canonicalKey(preferences[FONT_FAMILY_KEY] ?: "default")
                }

        val cardCornerRadiusFlow: Flow<Int> =
                context.dataStore.data.map { preferences ->
                        preferences[CARD_CORNER_RADIUS_KEY] ?: CardShapes.DEFAULT_CORNER_RADIUS_DP
                }

        val cardOpacityFlow: Flow<Float> =
                context.dataStore.data.map { preferences -> preferences[CARD_OPACITY_KEY] ?: 1.0f }

        val pcCardShapePresetFlow: Flow<Float> =
                context.dataStore.data.map { preferences ->
                        preferences[PC_CARD_SHAPE_PRESET_KEY] ?: DashboardShapes.SHAPE_PRESET_INHERIT
                }

        val telemetryCardShapePresetFlow: Flow<Float> =
                context.dataStore.data.map { preferences ->
                        preferences[TELEMETRY_CARD_SHAPE_PRESET_KEY] ?: DashboardShapes.SHAPE_PRESET_INHERIT
                }

        val connectionPreferencesFlow: Flow<ConnectionPreferences> =
                context.dataStore.data.map { preferences ->
                        ConnectionPreferences(
                                host = preferences[HOST_KEY] ?: DEFAULT_HOST_PLACEHOLDER,
                                port = preferences[PORT_KEY] ?: 5005,
                                macAddress = preferences[MAC_KEY] ?: "",
                                macManualHost = preferences[MAC_MANUAL_HOST_KEY] ?: "",
                                broadcastIp = preferences[BROADCAST_IP_KEY] ?: "255.255.255.255",
                                subnetMask = preferences[SUBNET_MASK_KEY] ?: "255.255.255.0"
                        )
                }

        val remoteDesktopPreferencesFlow: Flow<RemoteDesktopPreferences> =
                context.dataStore.data.map { preferences ->
                        RemoteDesktopPreferences(
                                quality = preferences[DESKTOP_QUALITY_KEY] ?: 95,
                                targetFps = preferences[DESKTOP_TARGET_FPS_KEY] ?: 120,
                                scale = preferences[DESKTOP_SCALE_KEY] ?: 0.5f,
                                directTouch = preferences[DESKTOP_DIRECT_TOUCH_KEY] ?: false,
                                pointerSpeed = preferences[DESKTOP_POINTER_SPEED_KEY] ?: 1.0f,
                                verticalScrollSensitivity =
                                        preferences[VERTICAL_SCROLL_SENSITIVITY_KEY] ?: 1.0f,
                                horizontalScrollSensitivity =
                                        preferences[HORIZONTAL_SCROLL_SENSITIVITY_KEY] ?: 1.0f,
                                cursorScale = preferences[DESKTOP_CURSOR_SCALE_KEY] ?: 1.0f,
                                displayTarget = preferences[DESKTOP_DISPLAY_TARGET_KEY] ?: "",
                                // DESKTOP_PRESET_KEY didn't exist before RemEx-vj31. An install that
                                // already has quality/fps/scale persisted (upgrading from the old
                                // 3-preset system) gets "custom" — those leftover values don't match
                                // the new named bundles, so labeling them "Smooth & Sharp" would lie
                                // about what's actually streaming. Only a truly fresh install (nothing
                                // ever persisted) gets the new default.
                                preset =
                                        preferences[DESKTOP_PRESET_KEY]
                                                ?: if (preferences[DESKTOP_QUALITY_KEY] == null &&
                                                        preferences[DESKTOP_TARGET_FPS_KEY] ==
                                                                null &&
                                                        preferences[DESKTOP_SCALE_KEY] == null
                                                ) {
                                                        "smooth_sharp"
                                                } else {
                                                        "custom"
                                                },
                                adaptiveScale = preferences[DESKTOP_ADAPTIVE_SCALE_KEY] ?: false
                        )
                }

        /** See hasCompletedOnboardingFlow for the nullable-type rationale — not needed here since
         *  showing the one-time overflow warning an extra time on a cold DataStore load is harmless. */
        val unlimitedWarningShownFlow: Flow<Boolean> =
                context.dataStore.data.map { preferences ->
                        preferences[DESKTOP_UNLIMITED_WARNING_SHOWN_KEY] ?: false
                }

        val personalizationPreferencesFlow: Flow<PersonalizationPreferences> =
                context.dataStore.data.map { preferences -> personalizationFrom(preferences) }

        /**
         * The address form's save: host, port AND the Wake-on-LAN fields the user can see and edit
         * there. Only the form may call this, because only the form shows the MAC it writes.
         */
        suspend fun saveConnectionSettings(
                host: String,
                port: Int,
                mac: String,
                broadcast: String,
                subnetMask: String
        ) {
                context.dataStore.edit { preferences ->
                        writeConnectionSettings(preferences, host, port, mac, broadcast, subnetMask)
                }
        }

        /**
         * A connect that names only WHERE to go: a Known PCs card, Home's Connect, a scanned QR code.
         *
         * HOST AND PORT ONLY (3.0 comb, mac-leak). These paths used to re-save the form's MAC,
         * broadcast and subnet alongside the new host, which re-stamped PC A's manual MAC as PC B's
         * (MAC_MANUAL_HOST_KEY = B) and undid RemEx-263f: Wake on PC B woke PC A. Worse, on a fresh
         * process the form's values had not loaded yet, so the same save wiped a manual MAC and reset
         * the broadcast and subnet to defaults. Leaving those fields alone lets [resolveMacAddress]
         * fall back to the MAC PC B itself reported.
         */
        suspend fun saveConnectionHost(host: String, port: Int) {
                context.dataStore.edit { preferences -> writeConnectionHost(preferences, host, port) }
        }

        // preset defaults to "custom": callers that save raw quality/fps/scale without going through
        // a named DesktopPreset (e.g. ConnectionViewModel's advanced connect form) are, by definition,
        // not applying one of the fixed bundles.
        suspend fun saveRemoteDesktopDefaults(
                quality: Int,
                targetFps: Int,
                scale: Float,
                preset: String = "custom"
        ) {
                context.dataStore.edit { preferences ->
                        preferences[DESKTOP_QUALITY_KEY] = quality.coerceIn(1, 100)
                        preferences[DESKTOP_TARGET_FPS_KEY] = targetFps.coerceIn(1, 360)
                        preferences[DESKTOP_SCALE_KEY] = scale.coerceIn(0.25f, 1.0f)
                        preferences[DESKTOP_PRESET_KEY] = preset
                }
        }

        suspend fun markUnlimitedWarningShown() {
                context.dataStore.edit { it[DESKTOP_UNLIMITED_WARNING_SHOWN_KEY] = true }
        }

        suspend fun saveRemoteDesktopDisplayTarget(target: String) {
                context.dataStore.edit { preferences ->
                        preferences[DESKTOP_DISPLAY_TARGET_KEY] = target
                }
        }

        /**
         * Records the MAC the host reported. Ignores a blank, which is how a host with no suitable
         * adapter says "ask the user" (RemEx-izuj).
         */
        suspend fun saveHostReportedMacAddress(mac: String) {
                if (mac.isBlank()) return
                context.dataStore.edit { preferences -> preferences[HOST_MAC_KEY] = mac }
        }

        suspend fun markOnboardingCompleted() {
                context.dataStore.edit { it[HAS_COMPLETED_ONBOARDING_KEY] = true }
        }

        suspend fun markDashboardCoachSeen() {
                context.dataStore.edit { it[DASHBOARD_COACH_SEEN_KEY] = true }
        }

        suspend fun resetDashboardCoach() {
                context.dataStore.edit { it[DASHBOARD_COACH_SEEN_KEY] = false }
        }

        suspend fun setRoutinesCoachSeen(seen: Boolean) {
                context.dataStore.edit { it[ROUTINES_COACH_SEEN_KEY] = seen }
        }

        suspend fun setFilesCoachSeen(seen: Boolean) {
                context.dataStore.edit { it[FILES_COACH_SEEN_KEY] = seen }
        }

        suspend fun markRoutinesOpened() {
                context.dataStore.edit { it[ROUTINES_OPENED_KEY] = true }
        }

        suspend fun getOrCreateClientId(): String {
                val existing = context.dataStore.data.first()[CLIENT_ID_KEY]
                if (!existing.isNullOrBlank()) {
                        return existing
                }

                val generated = UUID.randomUUID().toString().replace("-", "")
                context.dataStore.edit { preferences ->
                        if (preferences[CLIENT_ID_KEY].isNullOrBlank()) {
                                preferences[CLIENT_ID_KEY] = generated
                        }
                }

                return context.dataStore.data.first()[CLIENT_ID_KEY] ?: generated
        }

        suspend fun saveRemoteDesktopDirectTouch(enabled: Boolean) {
                context.dataStore.edit { preferences ->
                        preferences[DESKTOP_DIRECT_TOUCH_KEY] = enabled
                }
        }

        suspend fun saveRemoteDesktopAdaptiveScale(enabled: Boolean) {
                context.dataStore.edit { preferences ->
                        preferences[DESKTOP_ADAPTIVE_SCALE_KEY] = enabled
                }
        }

        suspend fun saveRemoteDesktopPointerSpeed(speed: Float) {
                context.dataStore.edit { preferences ->
                        preferences[DESKTOP_POINTER_SPEED_KEY] = speed.coerceIn(0.25f, 3.0f)
                }
        }

        suspend fun saveRemoteDesktopCursorScale(scale: Float) {
                context.dataStore.edit { preferences ->
                        preferences[DESKTOP_CURSOR_SCALE_KEY] = scale.coerceIn(0.5f, 2.5f)
                }
        }

        suspend fun saveRemoteDesktopScrollSensitivity(vertical: Float, horizontal: Float) {
                context.dataStore.edit { preferences ->
                        preferences[VERTICAL_SCROLL_SENSITIVITY_KEY] = vertical.coerceIn(0.1f, 5.0f)
                        preferences[HORIZONTAL_SCROLL_SENSITIVITY_KEY] =
                                horizontal.coerceIn(0.1f, 5.0f)
                }
        }

        suspend fun saveWidgetTelemetryPollSeconds(seconds: Int) {
                context.dataStore.edit { preferences ->
                        preferences[WIDGET_TELEMETRY_POLL_SECONDS_KEY] =
                                seconds.coerceIn(
                                        WIDGET_TELEMETRY_POLL_MIN,
                                        WIDGET_TELEMETRY_POLL_MAX
                                )
                }
        }

        suspend fun saveHomeLayout(layoutJson: String) {
                context.dataStore.edit { preferences ->
                        preferences[HOME_LAYOUT_JSON_KEY] = layoutJson
                }
        }

        suspend fun saveHomeEnabledCards(enabledCardsJson: String) {
                context.dataStore.edit { preferences ->
                        preferences[HOME_ENABLED_CARDS_JSON_KEY] = enabledCardsJson
                }
        }

        /**
         * One-time, idempotent migration off the universal clover default (decision #5) for the
         * pc/telemetry buckets only. Rewrites ONLY an absent or legacy-clover (18.0f) stored value
         * to INHERIT so existing cards adopt the new per-category shapes; a deliberately-chosen
         * non-clover shape is preserved. Never touches home_layout_json and must not be called from
         * inside an undo-tracked interaction (no beginInteraction()).
         */
        suspend fun migrateShapeDefaultsV2() {
                val prefs = context.dataStore.data.first()
                if (prefs[SHAPE_DEFAULTS_MIGRATED_V2_KEY] == true) return
                context.dataStore.edit { p ->
                        listOf(PC_CARD_SHAPE_PRESET_KEY, TELEMETRY_CARD_SHAPE_PRESET_KEY).forEach { key ->
                                val stored = p[key]
                                if (stored == null || stored == DashboardShapes.LEGACY_CLOVER_INDEX) {
                                        p[key] = DashboardShapes.SHAPE_PRESET_INHERIT
                                }
                        }
                        p[SHAPE_DEFAULTS_MIGRATED_V2_KEY] = true
                }
        }

        /**
         * Extends the clover-kill migration to the five non-home buckets, which decision #5
         * deliberately left at 18.0f when V2 shipped (RemEx-km0i.7, spec section 3.6).
         *
         * Non-destructive in the same way V2 is: it rewrites only a value that is ABSENT or still
         * the legacy clover. A user who deliberately picked 18.0f for one of these screens keeps
         * it - the two cases are indistinguishable in storage, and preserving a real choice matters
         * more than migrating every last default.
         */
        /**
         * The user's per-category shape choices. Absent entries mean INHERIT, so the map is sparse
         * and an untouched install yields an empty map rather than eight explicit sentinels.
         */
        val categoryShapePresetsFlow: Flow<Map<DashboardShapes.CardCategory, Float>> =
                context.dataStore.data.map { preferences ->
                        CATEGORY_SHAPE_PRESET_KEYS.mapNotNull { (category, key) ->
                                preferences[key]?.let { category to it }
                        }
                                .toMap()
                }

        suspend fun saveCategoryShapePreset(
                category: DashboardShapes.CardCategory,
                preset: Float,
        ) {
                val key = CATEGORY_SHAPE_PRESET_KEYS.getValue(category)
                context.dataStore.edit { it[key] = preset }
        }

        suspend fun migrateShapeDefaultsV3() {
                val prefs = context.dataStore.data.first()
                if (prefs[SHAPE_DEFAULTS_MIGRATED_V3_KEY] == true) return
                context.dataStore.edit { p ->
                        listOf(
                                        APP_LAUNCHER_CARD_SHAPE_PRESET_KEY,
                                        TASK_MANAGER_CARD_SHAPE_PRESET_KEY,
                                        REMOTE_DESKTOP_CARD_SHAPE_PRESET_KEY,
                                        REMOTE_CONTROL_CARD_SHAPE_PRESET_KEY,
                                )
                                .forEach { key ->
                                        val stored = p[key]
                                        if (stored == null || stored == DashboardShapes.LEGACY_CLOVER_INDEX) {
                                                p[key] = DashboardShapes.SHAPE_PRESET_INHERIT
                                        }
                                }
                        p[SHAPE_DEFAULTS_MIGRATED_V3_KEY] = true
                }
        }

        suspend fun saveMouseFabPosition(x: Float, y: Float) {
                context.dataStore.edit { preferences ->
                        preferences[MOUSE_FAB_X_KEY] = x
                        preferences[MOUSE_FAB_Y_KEY] = y
                }
        }

        suspend fun savePersonalization(
                themeMode: String,
                themePalette: String,
                themeStyle: String,
                themeSeedColor: String,
                themeSeedChroma: Float,
                themeContrast: Float,
                fontFamily: String,
                fontScale: Float,
                cardCornerRadius: Int,
                cardOpacity: Float,
                pcCardShapePreset: Float,
                telemetryCardShapePreset: Float,
                appLauncherCardShapePreset: Float,
                taskManagerCardShapePreset: Float,
                remoteDesktopCardShapePreset: Float,
                remoteControlCardShapePreset: Float,
                splashStyle: String
        ) {
                context.dataStore.edit { preferences ->
                        preferences[THEME_MODE_KEY] = themeMode
                        preferences[THEME_PALETTE_KEY] = themePalette
                        preferences[THEME_STYLE_KEY] = themeStyle
                        preferences[THEME_SEED_COLOR_KEY] = themeSeedColor
                        preferences[THEME_SEED_CHROMA_KEY] = themeSeedChroma
                        preferences[THEME_CONTRAST_KEY] = themeContrast
                        preferences[FONT_FAMILY_KEY] = fontFamily
                        preferences[FONT_SCALE_KEY] = fontScale.coerceIn(0.85f, 1.4f)
                        preferences[CARD_CORNER_RADIUS_KEY] = cardCornerRadius.coerceIn(4, 36)
                        preferences[CARD_OPACITY_KEY] = cardOpacity.coerceIn(0.1f, 1.0f)
                        preferences[PC_CARD_SHAPE_PRESET_KEY] = pcCardShapePreset
                        preferences[TELEMETRY_CARD_SHAPE_PRESET_KEY] = telemetryCardShapePreset
                        preferences[APP_LAUNCHER_CARD_SHAPE_PRESET_KEY] = appLauncherCardShapePreset
                        preferences[TASK_MANAGER_CARD_SHAPE_PRESET_KEY] = taskManagerCardShapePreset
                        preferences[REMOTE_DESKTOP_CARD_SHAPE_PRESET_KEY] =
                                remoteDesktopCardShapePreset
                        preferences[REMOTE_CONTROL_CARD_SHAPE_PRESET_KEY] =
                                remoteControlCardShapePreset
                        preferences[SPLASH_STYLE_KEY] = splashStyle
                        preferences[SPLASH_STYLE_MIGRATED_V3_KEY] = true
                }
        }

        /**
         * Persists the app background choice (RemEx-pp4cm.17). Its own write, not part of
         * [savePersonalization]: that call carries every other appearance setting, and the
         * background needs no one of them to change with it.
         */
        suspend fun saveBackground(style: String, intensity: Float) {
                context.dataStore.edit { preferences -> writeBackground(preferences, style, intensity) }
        }

        suspend fun recordRandomSplash(style: String) {
                context.dataStore.edit { preferences -> preferences[SPLASH_LAST_RANDOM_KEY] = style }
        }

        /**
         * One-time, idempotent move of every upgrading user, whatever style they had, onto Live
         * Handshake (RemEx-8g6n0; rule in [SplashStyles]). The read path already applies the same
         * rule, so this only makes it durable; once it has run, a style picked afterwards sticks.
         */
        suspend fun migrateSplashStyleDefault() {
                val prefs = context.dataStore.data.first()
                if (prefs[SPLASH_STYLE_MIGRATED_V3_KEY] == true) return
                context.dataStore.edit { p ->
                        if (p[SPLASH_STYLE_MIGRATED_V3_KEY] == true) return@edit
                        SplashStyles.migratedValue(p[SPLASH_STYLE_KEY], migrated = false)?.let {
                                p[SPLASH_STYLE_KEY] = it
                        }
                        p[SPLASH_STYLE_MIGRATED_V3_KEY] = true
                }
        }

        /**
         * Persists the Material You dynamic-color toggle immediately — a switch flip should
         * not ride the debounced personalization save path (RemEx-9429).
         */
        suspend fun setDynamicColor(enabled: Boolean) {
                context.dataStore.edit { preferences ->
                        preferences[DYNAMIC_COLOR_KEY] = enabled
                }
        }

        // ── File transfer shared folders ──────────────────────────────────────────

        val sharedFolderUrisFlow: Flow<Set<String>> =
                context.dataStore.data.map { prefs -> prefs[SHARED_FOLDER_URIS_KEY] ?: emptySet() }

        suspend fun addSharedFolderUri(uri: String) {
                context.dataStore.edit { prefs ->
                        prefs[SHARED_FOLDER_URIS_KEY] =
                                (prefs[SHARED_FOLDER_URIS_KEY] ?: emptySet()) + uri
                }
        }

        suspend fun removeSharedFolderUri(uri: String) {
                context.dataStore.edit { prefs ->
                        prefs[SHARED_FOLDER_URIS_KEY] =
                                (prefs[SHARED_FOLDER_URIS_KEY] ?: emptySet()) - uri
                }
        }

        // Phone-only bookmarks for the File Transfer screen (file browser redesign, 2026-10-08). Folders the
        // person added to browse ON THE PHONE. Deliberately its own key: AndroidFileTransferHost and
        // SharedPathPolicy read only SHARED_FOLDER_URIS_KEY, so a bookmark is never visible to the PC until the
        // person turns on "Share with PC", which adds it to that list. Not exported (SettingsExport allowlists).
        private val phoneBookmarkUrisKey = stringSetPreferencesKey("phone_bookmark_uris")

        val phoneBookmarkUrisFlow: Flow<Set<String>> =
                context.dataStore.data.map { prefs -> prefs[phoneBookmarkUrisKey] ?: emptySet() }

        suspend fun setPhoneBookmark(uri: String, bookmarked: Boolean) {
                context.dataStore.edit { prefs ->
                        val current = prefs[phoneBookmarkUrisKey] ?: emptySet()
                        prefs[phoneBookmarkUrisKey] = if (bookmarked) current + uri else current - uri
                }
        }

        // "Let your PC change files" (RemEx-fgmne). OFF BY DEFAULT, and it is the person's call alone: with
        // it off the phone refuses every rename, move, copy, delete and new-folder request from the PC,
        // however writable the shared folder is, and tells the PC it is off. It does not widen WHAT is
        // shared; it only decides whether the PC may change files inside what already is.
        private val pcMayChangeFilesKey = booleanPreferencesKey("file_pc_may_change_files")

        val pcMayChangeFilesFlow: Flow<Boolean> =
                context.dataStore.data.map { prefs -> prefs[pcMayChangeFilesKey] ?: false }

        suspend fun setPcMayChangeFiles(enabled: Boolean) {
                context.dataStore.edit { prefs -> prefs[pcMayChangeFilesKey] = enabled }
        }

        // Screen sharing to the PC (RemEx-lycq5). The preset is stored by MirrorPreset name; an unknown
        // or missing one reads as Balanced, the spec's default.
        private val screenDefaultPresetKey = stringPreferencesKey("screen_default_preset")
        private val screenPickOneAppKey = booleanPreferencesKey("screen_pick_one_app")
        private val screenKeepOnKey = booleanPreferencesKey("screen_keep_on")

        val screenDefaultPresetFlow: Flow<MirrorPreset> =
                context.dataStore.data.map { prefs ->
                        MirrorPreset.entries.firstOrNull { it.name == prefs[screenDefaultPresetKey] } ?: MirrorPreset.BALANCED
                }

        suspend fun setScreenDefaultPreset(preset: MirrorPreset) {
                context.dataStore.edit { prefs -> prefs[screenDefaultPresetKey] = preset.name }
        }

        val screenPickOneAppFlow: Flow<Boolean> =
                context.dataStore.data.map { prefs -> prefs[screenPickOneAppKey] ?: false }

        suspend fun setScreenPickOneApp(enabled: Boolean) {
                context.dataStore.edit { prefs -> prefs[screenPickOneAppKey] = enabled }
        }

        val screenKeepOnFlow: Flow<Boolean> =
                context.dataStore.data.map { prefs -> prefs[screenKeepOnKey] ?: true }

        suspend fun setScreenKeepOn(enabled: Boolean) {
                context.dataStore.edit { prefs -> prefs[screenKeepOnKey] = enabled }
        }

        // "Let your PC control this phone" (phone-window phase 2). Off by default.
        private val screenPcMayControlKey = booleanPreferencesKey("screen_pc_may_control")

        val pcMayControlFlow: Flow<Boolean> =
                context.dataStore.data.map { prefs -> prefs[screenPcMayControlKey] ?: false }

        /** Read fresh for every PC input: the phone is the trust boundary, so never a collected snapshot. */
        suspend fun pcMayControlNow(): Boolean {
                return context.dataStore.data.first()[screenPcMayControlKey] ?: false
        }

        // Never stored on without the disclosure's recorded consent, whatever a caller passes.
        suspend fun setPcMayControl(enabled: Boolean) {
                context.dataStore.edit { prefs ->
                        prefs[screenPcMayControlKey] = enabled && prefs[screenPcControlConsentedKey] == true
                }
        }

        // Set only by "Agree and continue" on the control disclosure. settings.preferences_pb is excluded from
        // backup, so a reinstall or cleared data shows the disclosure again.
        private val screenPcControlConsentedKey = booleanPreferencesKey("screen_pc_control_consented")

        val pcControlConsentedFlow: Flow<Boolean> =
                context.dataStore.data.map { prefs -> prefs[screenPcControlConsentedKey] ?: false }

        suspend fun recordPcControlConsent() {
                context.dataStore.edit { prefs -> prefs[screenPcControlConsentedKey] = true }
        }

        // "No thanks" on the disclosure opened from Home's offer hides that offer for good. Backup-excluded and not
        // exported, like the consent above; Settings > Screen sharing still offers control.
        private val screenPcControlHomeOfferDismissedKey = booleanPreferencesKey("screen_pc_control_home_offer_dismissed")

        val pcControlHomeOfferDismissedFlow: Flow<Boolean> =
                context.dataStore.data.map { prefs -> prefs[screenPcControlHomeOfferDismissedKey] ?: false }

        suspend fun dismissPcControlHomeOffer() {
                context.dataStore.edit { prefs -> prefs[screenPcControlHomeOfferDismissedKey] = true }
        }

        // Home's Disconnect, kept across process death (RemEx-172ba). Not exported: it is this phone's
        // connection state, not a preference to carry to another phone.
        private val userDisconnectedKey = booleanPreferencesKey("user_disconnected")

        val userDisconnectedFlow: Flow<Boolean> =
                context.dataStore.data.map { prefs -> prefs[userDisconnectedKey] ?: false }

        suspend fun setUserDisconnected(disconnected: Boolean) {
                context.dataStore.edit { prefs -> prefs[userDisconnectedKey] = disconnected }
        }

        // Files: "Show hidden items" (RemEx-wqo7a.6). Off by default, like Windows Explorer; only
        // changes what the listing shows, never what a transfer brings across.
        private val fileManagerShowHiddenKey = booleanPreferencesKey("file_manager_show_hidden")

        val fileManagerShowHiddenFlow: Flow<Boolean> =
                context.dataStore.data.map { prefs -> prefs[fileManagerShowHiddenKey] ?: false }

        suspend fun setFileManagerShowHidden(show: Boolean) {
                context.dataStore.edit { prefs -> prefs[fileManagerShowHiddenKey] = show }
        }

        // Files: sort order ("FIELD:asc|desc") and list/grid view, remembered between visits.
        private val fileManagerSortKey = stringPreferencesKey("file_manager_sort")
        private val fileManagerViewModeKey = stringPreferencesKey("file_manager_view_mode")

        val fileManagerSortFlow: Flow<String?> =
                context.dataStore.data.map { prefs -> prefs[fileManagerSortKey] }

        suspend fun setFileManagerSort(encoded: String) {
                context.dataStore.edit { prefs -> prefs[fileManagerSortKey] = encoded }
        }

        val fileManagerViewModeFlow: Flow<String?> =
                context.dataStore.data.map { prefs -> prefs[fileManagerViewModeKey] }

        suspend fun setFileManagerViewMode(mode: String) {
                context.dataStore.edit { prefs -> prefs[fileManagerViewModeKey] = mode }
        }

        // ── File-sharing 2.1: full-browse SAF root + per-device trust ─────────────
        // (plan §2). Full-browse is a single SAF ACTION_OPEN_DOCUMENT_TREE grant of a storage root,
        // exposed as a "volume" to a consenting paired PC. Per-device trust keys follow the plan's
        // fileTrust_<deviceId>_fullBrowse / _autoAccept scheme. The full SAF picker + consent UI land
        // in WP9; these accessors are the persistence plumbing WP6 relies on.

        val fullBrowseRootUriFlow: Flow<String?> =
                context.dataStore.data.map { prefs -> prefs[FULL_BROWSE_ROOT_URI_KEY] }

        suspend fun setFullBrowseRootUri(uri: String) {
                context.dataStore.edit { prefs -> prefs[FULL_BROWSE_ROOT_URI_KEY] = uri }
        }

        suspend fun clearFullBrowseRootUri() {
                context.dataStore.edit { prefs -> prefs.remove(FULL_BROWSE_ROOT_URI_KEY) }
        }

        private fun fileTrustFullBrowseKey(deviceId: String) =
                booleanPreferencesKey("fileTrust_${deviceId}_fullBrowse")

        private fun fileTrustAutoAcceptKey(deviceId: String) =
                booleanPreferencesKey("fileTrust_${deviceId}_autoAccept")

        fun fileTrustFullBrowseFlow(deviceId: String): Flow<Boolean> =
                context.dataStore.data.map { prefs -> prefs[fileTrustFullBrowseKey(deviceId)] ?: false }

        fun fileTrustAutoAcceptFlow(deviceId: String): Flow<Boolean> =
                context.dataStore.data.map { prefs -> prefs[fileTrustAutoAcceptKey(deviceId)] ?: false }

        suspend fun setFileTrustFullBrowse(deviceId: String, granted: Boolean) {
                context.dataStore.edit { prefs -> prefs[fileTrustFullBrowseKey(deviceId)] = granted }
        }

        suspend fun setFileTrustAutoAccept(deviceId: String, enabled: Boolean) {
                context.dataStore.edit { prefs -> prefs[fileTrustAutoAcceptKey(deviceId)] = enabled }
        }

        // ── Known PCs: per-PC nickname and last-connected record (RemEx-k62t) ─────
        // Keyed by HostIdentity, NEVER by address: one PC answers at a LAN IP, a Tailscale address
        // and a hostname, so an address-keyed nickname would show one machine three times with a
        // third of the user's settings each. Same prefixed-key shape as fileTrust_ above; the
        // scheme itself lives in KnownHosts so it can be tested without DataStore.

        private fun knownHostNicknameKey(identity: String) =
                stringPreferencesKey(KnownHosts.nicknameKeyName(identity))

        private fun knownHostLastAddressKey(identity: String) =
                stringPreferencesKey(KnownHosts.lastAddressKeyName(identity))

        private fun knownHostLastPortKey(identity: String) =
                intPreferencesKey(KnownHosts.lastPortKeyName(identity))

        private fun knownHostLastConnectedKey(identity: String) =
                longPreferencesKey(KnownHosts.lastConnectedKeyName(identity))

        private fun knownHostMachineNameKey(identity: String) =
                stringPreferencesKey(KnownHosts.machineNameKeyName(identity))

        val knownHostRecordsFlow: Flow<Map<String, KnownHostRecord>> =
                context.dataStore.data.map { prefs ->
                        KnownHosts.parseRecords(prefs.asMap().mapKeys { it.key.name })
                }

        /** Blank clears the nickname rather than storing one, so the row falls back to its address. */
        suspend fun setKnownHostNickname(identity: String, nickname: String) {
                if (identity.isBlank()) return
                context.dataStore.edit { prefs ->
                        val trimmed = nickname.trim()
                        if (trimmed.isEmpty()) prefs.remove(knownHostNicknameKey(identity))
                        else prefs[knownHostNicknameKey(identity)] = trimmed
                }
        }

        /**
         * Records a connection that actually succeeded.
         *
         * Attempts are deliberately not recorded: "last connected" ordering the user can trust has
         * to mean connected, or a PC that is powered off climbs to the top of the list every time
         * they try it and fail.
         */
        suspend fun recordKnownHostConnection(
                identity: String,
                address: String,
                port: Int,
                atMillis: Long
        ) {
                if (identity.isBlank() || address.isBlank()) return
                context.dataStore.edit { prefs ->
                        prefs[knownHostLastAddressKey(identity)] = address
                        prefs[knownHostLastPortKey(identity)] = port
                        prefs[knownHostLastConnectedKey(identity)] = atMillis
                }
        }

        /**
         * Remembers the machine name a PC reported in its `host_info` (RemEx-odqj5), so a known PC
         * with no nickname is labelled by name rather than by IP.
         *
         * Written on every connect, not only at pairing, because that is the only path that reaches
         * PCs paired before this existed. A blank name is ignored rather than stored: it is how an
         * older PC says nothing, and overwriting a name the PC reported last time with it would put
         * the IP back on the row. Skips the write when the stored name already matches, so a reconnect
         * does not rewrite DataStore (and re-emit every collector) for nothing.
         */
        suspend fun recordKnownHostMachineName(identity: String, machineName: String) {
                val trimmed = machineName.trim()
                if (identity.isBlank() || trimmed.isEmpty()) return
                context.dataStore.edit { prefs ->
                        if (prefs[knownHostMachineNameKey(identity)] != trimmed) {
                                prefs[knownHostMachineNameKey(identity)] = trimmed
                        }
                }
        }

        // ── Home pinned sensors, one cache per PC (RemEx-wqo7a.6) ─────────────────
        // Keyed by HostIdentity like the known-host keys above; the key scheme and the JSON live in
        // HomePins so they are testable without DataStore.

        private fun homePinsKey(identity: String) = stringPreferencesKey(HomePins.cacheKeyName(identity))

        /** The last pinned-sensor list seen for this PC, or null when there is none or it is unreadable. */
        suspend fun loadHomePinsCache(identity: String): HomePinsCache? {
                if (identity.isBlank()) return null
                return HomePins.decodeCache(context.dataStore.data.first()[homePinsKey(identity)])
        }

        /** Skips the write when nothing changed, so a repeated sync does not re-emit every collector. */
        suspend fun saveHomePinsCache(identity: String, cache: HomePinsCache) {
                if (identity.isBlank()) return
                val encoded = HomePins.encodeCache(cache)
                context.dataStore.edit { prefs ->
                        if (prefs[homePinsKey(identity)] != encoded) prefs[homePinsKey(identity)] = encoded
                }
        }

        /**
         * Moves a PC's remembered details onto the identity it has after a certificate change
         * (RemEx-bye7).
         *
         * ONLY THE NICKNAME (AND THE REPORTED MACHINE NAME, RemEx-odqj5) IS CARRIED, and the
         * omissions are the point. The address, port and
         * timestamp are all being written by the connection that triggered this, so copying the old
         * ones would either be redundant or actively wrong — an older "last connected" would sort
         * the PC the user is sitting on below one they have not touched in a week. The nickname is
         * the only thing here that a person chose and that no reconnection can reproduce.
         *
         * A NICKNAME ALREADY ON THE DESTINATION WINS, and the case is DHCP address reuse rather than
         * a contrived one. PC A, "Studio", was paired at 192.168.1.50; the router later gives .50 to
         * PC B, which is separately paired under its own hostname and named "Laptop". Connecting to
         * .50 shows a certificate change, the user believes the reinstall story and confirms — and
         * the re-pair derives PC B's identity, which already has a live row. The recorded decision
         * covers a NEW row inheriting a name; it does not cover silently relabelling a different PC
         * the user is still paired to. Skipping the write also makes this idempotent under replay.
         *
         * A blank source nickname is not written either, so a PC that never had one does not gain an
         * empty entry.
         *
         * The source's remaining keys are then dropped. NOTE WHAT THAT DOES AND DOES NOT DO: it does
         * not make the old row disappear. Rows come from the pinned-host map via
         * `KnownHosts.build`/`groupByIdentity`, and the old one goes because `confirmCertRepair`
         * called `PinnedHostStore.forgetHost`, which removes every alias holding the old hash. This
         * removal is orphan-preference hygiene — worth doing so a dead identity stops carrying a
         * nickname and a timestamp, but not the mechanism that clears the list.
         *
         * This and the `recordKnownHostConnection` that follows it are two separate DataStore
         * transactions, deliberately not merged. Cancellation between them leaves the new row named
         * but unstamped, which the next connection repairs, and the nickname — the thing that cannot
         * be reproduced — is the half that lands first.
         */
        suspend fun migrateKnownHostIdentity(oldIdentity: String, newIdentity: String) {
                if (oldIdentity.isBlank() || newIdentity.isBlank()) return
                if (oldIdentity == newIdentity) return
                context.dataStore.edit { prefs ->
                        val nickname = prefs[knownHostNicknameKey(oldIdentity)]?.trim()
                        val destinationAlreadyNamed =
                                !prefs[knownHostNicknameKey(newIdentity)].isNullOrBlank()
                        if (!nickname.isNullOrEmpty() && !destinationAlreadyNamed) {
                                prefs[knownHostNicknameKey(newIdentity)] = nickname
                        }

                        // The machine name follows on the same destination-wins rule (RemEx-odqj5).
                        // The repaired PC's own host_info may already have written a fresh one under
                        // the new identity, and that is the better reading; the old one only fills
                        // the gap until it arrives, so the row never flashes back to its IP.
                        val machineName = prefs[knownHostMachineNameKey(oldIdentity)]?.trim()
                        if (!machineName.isNullOrEmpty() &&
                                        prefs[knownHostMachineNameKey(newIdentity)].isNullOrBlank()
                        ) {
                                prefs[knownHostMachineNameKey(newIdentity)] = machineName
                        }

                        prefs.remove(knownHostNicknameKey(oldIdentity))
                        prefs.remove(knownHostLastAddressKey(oldIdentity))
                        prefs.remove(knownHostLastPortKey(oldIdentity))
                        prefs.remove(knownHostLastConnectedKey(oldIdentity))
                        prefs.remove(knownHostMachineNameKey(oldIdentity))
                }
        }

        /**
         * Drops everything remembered about one PC.
         *
         * Called when the user unpairs it. Leaving the nickname behind would silently re-attach it
         * to the next PC that derived the same identity — which can only be the same machine, but
         * would also mean an unpair that did not forget.
         */
        suspend fun forgetKnownHost(identity: String) {
                if (identity.isBlank()) return
                context.dataStore.edit { prefs ->
                        prefs.remove(knownHostNicknameKey(identity))
                        prefs.remove(knownHostLastAddressKey(identity))
                        prefs.remove(knownHostLastPortKey(identity))
                        prefs.remove(knownHostLastConnectedKey(identity))
                        prefs.remove(knownHostMachineNameKey(identity))
                }
        }

        // ── Recent connections: the last few ADDRESSES, whichever PC (RemEx-obxlo) ───
        // The mirror image of the known-host record above, and both are needed. That one is
        // identity-keyed so a machine reached three ways keeps one nickname; this one is
        // address-keyed because "where did I connect" is a question the identity grouping
        // deliberately throws away. Not derived from the pinned-host store either, so an entry
        // outlives its pairing and a reinstalled PC stays one tap from being paired again.
        //
        // The whole list lives under one key so it is rewritten atomically; the ordering, the caps
        // and the parsing live in RecentConnections, where they can be tested without DataStore.

        private val recentConnectionsKey = stringPreferencesKey(RecentConnections.KeyName)

        // The share target's recent destination folders (RemEx-172ba); rules in ShareRecentFolders.
        private val shareRecentFoldersKey = stringPreferencesKey("share_recent_folders_v1")

        val shareRecentFoldersFlow: Flow<List<com.clindsay94.remex.share.ShareRecentFolder>> =
                context.dataStore.data.map { prefs ->
                        com.clindsay94.remex.share.ShareRecentFolders.parse(prefs[shareRecentFoldersKey])
                }

        /** Read-modify-write inside the transaction, like [recordRecentConnection]. */
        suspend fun recordShareRecentFolder(folder: com.clindsay94.remex.share.ShareRecentFolder) {
                context.dataStore.edit { prefs ->
                        val updated =
                                com.clindsay94.remex.share.ShareRecentFolders.record(
                                        com.clindsay94.remex.share.ShareRecentFolders.parse(prefs[shareRecentFoldersKey]),
                                        folder
                                )
                        prefs[shareRecentFoldersKey] = com.clindsay94.remex.share.ShareRecentFolders.encode(updated)
                }
        }

        val recentConnectionsFlow: Flow<List<RecentConnection>> =
                context.dataStore.data.map { prefs ->
                        RecentConnections.parse(prefs[recentConnectionsKey])
                }

        /**
         * Records a connection that actually succeeded.
         *
         * The read-modify-write happens INSIDE the transaction rather than against a value read
         * beforehand. Two connections landing close together — a host switch is exactly that — would
         * otherwise both start from the same list and the second would drop the first.
         */
        suspend fun recordRecentConnection(
                address: String,
                port: Int,
                identity: String,
                atMillis: Long
        ) {
                if (address.isBlank()) return
                context.dataStore.edit { prefs ->
                        val updated =
                                RecentConnections.record(
                                        existing =
                                                RecentConnections.parse(prefs[recentConnectionsKey]),
                                        address = address,
                                        port = port,
                                        identity = identity,
                                        atMillis = atMillis
                                )
                        prefs[recentConnectionsKey] = RecentConnections.encode(updated)
                }
        }

        /** Drops every remembered address of a PC the user just unpaired. */
        suspend fun forgetRecentConnectionsOf(identity: String, addresses: Collection<String>) {
                context.dataStore.edit { prefs ->
                        val updated =
                                RecentConnections.forgetMachine(
                                        existing =
                                                RecentConnections.parse(prefs[recentConnectionsKey]),
                                        identity = identity,
                                        addresses = addresses
                                )
                        prefs[recentConnectionsKey] = RecentConnections.encode(updated)
                }
        }

        /** Drops one address, for a row no unpair can reach because nothing is paired at it. */
        suspend fun forgetRecentConnection(address: String) {
                if (address.isBlank()) return
                context.dataStore.edit { prefs ->
                        val updated =
                                RecentConnections.forgetAddress(
                                        existing =
                                                RecentConnections.parse(prefs[recentConnectionsKey]),
                                        address = address
                                )
                        prefs[recentConnectionsKey] = RecentConnections.encode(updated)
                }
        }
}
