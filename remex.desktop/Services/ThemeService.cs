using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Material.Styles.Themes;
using Remex.Desktop.Models;
using Remex.Core.Models;
using Remex.Core.Theming;
using Remex.Core.Theming.Mcu;
using System.Diagnostics;
using System.Threading;

namespace Remex.Desktop.Services;

public class ThemeService : IDisposable
{
    public event Action<CustomizationSettings>? CustomizationApplied;
    private readonly ResourceDictionary _overrideResources = new();

    /// <summary>
    /// Personalize → Text (RemEx-jt6w5). Owned here rather than DI-registered so the ~20 tests that
    /// construct <c>new ThemeService()</c> keep working, and so the apply moment is exactly
    /// <see cref="ApplyCustomizationCore"/>'s — profile load and every settings change.
    /// </summary>
    public TypographyService Typography { get; } = new();

    /// <summary>
    /// The base-theme <see cref="ResourceInclude"/> this service last merged into
    /// <c>Application.Resources</c>, so the next switch can remove EXACTLY that one.
    /// </summary>
    /// <remarks>
    /// Null until the first switch, at which point <see cref="SwapBaseTheme"/> adopts the include
    /// <c>App.axaml</c> declared instead — see the comment there for why anything else merged into
    /// <c>Application.Resources</c> has to survive.
    /// </remarks>
    private IResourceProvider? _baseThemeResources;

    /// <summary>
    /// The seed used when the saved accent will not parse. Kept equal to
    /// <c>CustomizationSettings.AccentColor</c>'s own default on purpose: a user with a broken accent
    /// should land where a user with no accent lands, not somewhere third.
    /// </summary>
    internal const string FallbackAccentSeed = "#6C4CFF";

    /// <summary>
    /// <see cref="FallbackAccentSeed"/> as a colour, for callers that need the seed rather than the
    /// string — the Palette Studio initialises its HCT axes from this when the saved accent will not
    /// parse, so the sliders and the painted window agree about what a broken seed means.
    /// </summary>
    /// <remarks>
    /// TryParse ON A CONSTANT, for the same reason the apply path uses it: <c>Parse</c> throws, and a
    /// throw from a static initialiser is a type that can never be loaded. The literal second branch
    /// makes that structurally impossible rather than merely unlikely.
    /// </remarks>
    internal static readonly Color FallbackAccentColor =
        Color.TryParse(FallbackAccentSeed, out var fallback) ? fallback : Color.FromRgb(0x6C, 0x4C, 0xFF);

    /// <summary>
    /// Minimum alpha (as a 0..1 fraction) for popup surfaces — ComboBox dropdowns, ContextMenu,
    /// MenuFlyout — regardless of how low the Card Opacity slider (<see cref="CustomizationSettings.GlassOpacity"/>)
    /// is set. Cards themselves have no floor and can go fully transparent; a popup that goes with
    /// them is unreadable rather than stylish, since its only content is text over whatever is
    /// behind the window (Connor, 2026-08-31). Below this floor popups clamp here; above it they
    /// keep tracking the slider like a card does. One named constant so the number is easy to retune.
    /// </summary>
    internal const double PopupOpacityFloor = 0.40;

    public ThemeService()
    {
        LocalizationService.Instance.PropertyChanged += OnUiLanguageChanged;

        // Add our override dictionary to the application resources.
        // We ensure it's added after theme files so it takes precedence.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (Application.Current != null)
            {
                Application.Current.Resources.MergedDictionaries.Add(_overrideResources);
                // Contains-guarded: TypographyService's own constructor may already have merged
                // Overrides (see the Contains guard inside TypographyService.Apply for why either
                // side can run first, and why both must guard).
                var mergedDictionaries = Application.Current.Resources.MergedDictionaries;
                if (!mergedDictionaries.Contains(Typography.Overrides))
                {
                    mergedDictionaries.Add(Typography.Overrides);
                }
            }
        });
    }

    public void Dispose()
    {
        CustomizationApplied = null;
        DetachOsThemeListener();
        LocalizationService.Instance.PropertyChanged -= OnUiLanguageChanged;
    }

    // ─── Page title fonts follow the UI language (RemEx-kq10x.4) ────────────────────────────────

    /// <summary>The title and subtitle fonts from the last apply, before the language rule.</summary>
    private string? _configuredTitleFont;
    private string? _configuredSubtitleFont;

    /// <summary>
    /// Writes PageTitleFontFamily and PageSubtitleFontFamily for the current UI language. The bundled
    /// display fonts are Latin-only, so <see cref="PageDisplayFontRule"/> swaps in a font that covers
    /// the language's script. Resolved through the same guard as the other fonts, so a font that
    /// can't load falls back to Orbitron instead of freezing the UI thread at render time.
    /// </summary>
    private void ApplyPageDisplayFonts(Application app)
    {
        if (_configuredTitleFont is null || _configuredSubtitleFont is null) return;
        var culture = LocalizationService.Instance.CultureTag;
        SetOwnResourceIfChanged(app.Resources, "PageTitleFontFamily", ResolveDisplayFont(
            PageDisplayFontRule.ForLanguage(culture, _configuredTitleFont), PageDisplayFontRule.DefaultTitleFont));
        SetOwnResourceIfChanged(app.Resources, "PageSubtitleFontFamily", ResolveDisplayFont(
            PageDisplayFontRule.ForLanguage(culture, _configuredSubtitleFont), PageDisplayFontRule.DefaultSubtitleFont));
    }

    private static FontFamily ResolveDisplayFont(string font, string fallbackUri) =>
        font == PageDisplayFontRule.PlatformDefault
            ? FontFamily.Default
            : SystemFontService.ResolveFontOrDefault(font, fallbackUri);

    /// <summary>
    /// Live language switch: LocalizationService raises PropertyChanged with an empty name once per
    /// switch (after the indexer notifications), so the fonts are re-applied once, on the UI thread.
    /// </summary>
    private void OnUiLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.PropertyName)) return;
        void Reapply()
        {
            if (Application.Current is { } app) ApplyPageDisplayFonts(app);
        }
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Reapply();
        else Avalonia.Threading.Dispatcher.UIThread.Post(Reapply);
    }

    // ─── System mode: follow the OS light/dark setting, live (RemEx-zk5bc) ──────────────────────

    /// <summary>The last settings applied, so an OS theme flip can re-run the same apply.</summary>
    private CustomizationSettings? _lastApplied;

    // ─── Hardware accent injection: the seed is a live override, never a preference (RemEx-w6c4s) ─

    /// <summary>
    /// The user's own most-recently-requested customization — set on every call to
    /// <see cref="ApplyCustomization"/> from the caller's own settings, and never from a
    /// hardware-overridden clone. This is what "the user's chosen seed" means when a hardware
    /// accent override is cleared: whatever was last actually requested, unmodified.
    /// </summary>
    /// <remarks>
    /// THE INVARIANT HAS EXACTLY ONE OTHER WAY IN, AND IT IS CLOSED DELIBERATELY. An earlier
    /// revision of this comment asserted the "never" and was wrong: <see cref="_lastApplied"/>
    /// holds the EFFECTIVE settings (hardware clone included), and
    /// <see cref="OnOsColorValuesChanged"/> used to re-apply from it, which routed the override
    /// colour back through <see cref="ApplyCustomization"/> and overwrote this field. That handler
    /// now prefers this field. If a third caller of <see cref="ApplyCustomization"/> ever appears,
    /// check what it is passing before trusting the word "never" above.
    /// </remarks>
    private CustomizationSettings? _userSettings;

    /// <summary>The user's own most-recently-requested settings — see <see cref="_userSettings"/>.</summary>
    /// <remarks>
    /// A TEST SEAM THAT PRODUCTION ALSO READS (perf P0-18). <c>DashboardLayoutService.LoadAsyncCore</c>
    /// compares a freshly loaded customization against this to skip re-applying a theme that is
    /// already requested. Set synchronously by <see cref="ApplyCustomization"/>, before its post,
    /// so a load that runs before the posted apply has landed still sees what was asked for.
    /// </remarks>
    internal CustomizationSettings? UserSettings => _userSettings;

    /// <summary>
    /// How this service gets onto the UI thread. Production leaves it alone; a test replaces it
    /// with <c>a =&gt; a()</c> to run the hop inline (RemEx-w6c4s).
    /// </summary>
    /// <remarks>
    /// THIS EXISTS SO A TEST CAN OBSERVE A RESTORE IT DID NOT PERFORM ITSELF. There is no
    /// Avalonia.Headless reference in the test assembly, so nothing pumps the dispatcher and a
    /// posted callback never runs. The first version of the restore test worked around that by
    /// calling the apply itself — which meant it passed with <see cref="ClearHardwareAccent"/>'s
    /// restore deleted, proving only that the generator is deterministic. Measured by injection,
    /// not guessed. With this seam the test asserts on the palette before and after a clear and
    /// touches nothing in between, so deleting the restore fails it.
    /// </remarks>
    internal Action<Action> PostToUiThread { get; set; } =
        static action => Avalonia.Threading.Dispatcher.UIThread.Post(() => action());

    /// <summary>
    /// The live hardware accent, when hardware sync is on and has reported a colour. Layered onto
    /// <see cref="_userSettings"/>'s <c>AccentColor</c> for palette generation only — it is never
    /// written into <see cref="_userSettings"/> itself, so it never reaches a saved profile.
    /// </summary>
    private Color? _hardwareAccentOverride;

    /// <summary>The platform-settings instance the listener is attached to, null when detached.</summary>
    /// <remarks>
    /// The INSTANCE is kept, not a bool: unsubscribing requires the same object that was
    /// subscribed to, and asking Avalonia again at detach time could hand back a different one.
    /// Attached only while the applied mode is <see cref="ThemeModes.System"/> — Light and Dark
    /// pin regardless of the OS, so holding a handler for them would be a leak with no effect.
    /// </remarks>
    private Avalonia.Platform.IPlatformSettings? _osListenerTarget;

    /// <summary>
    /// Resolves whether the palette is light. Pure and internal so the precedence — explicit mode
    /// first, then the legacy <c>UseLightPalette</c>-then-preset chain for profiles that predate
    /// the mode — is pinned by tests rather than re-derived by readers.
    /// </summary>
    /// <param name="osIsLight">
    /// The OS answer, or <c>null</c> when the platform cannot say — System mode then falls back to
    /// dark, matching what every profile painted before the mode existed.
    /// </param>
    internal static bool ResolveIsLight(CustomizationSettings settings, SeedPreset preset, bool? osIsLight) =>
        settings.ThemeMode switch
        {
            ThemeModes.Light => true,
            ThemeModes.Dark => false,
            ThemeModes.System => osIsLight ?? false,
            // null, or a value written by a newer build this one does not know: the legacy chain.
            _ => settings.UseLightPalette ?? preset.IsLight ?? false,
        };

    /// <summary>What the OS says right now, or <c>null</c> where it cannot be asked.</summary>
    internal static bool? TryGetOsIsLight()
    {
        var platform = Application.Current?.PlatformSettings;
        if (platform is null) return null;
        return platform.GetColorValues().ThemeVariant == Avalonia.Platform.PlatformThemeVariant.Light;
    }

    private void AttachOsThemeListener()
    {
        if (_osListenerTarget is not null) return;
        var platform = Application.Current?.PlatformSettings;
        if (platform is null) return;
        platform.ColorValuesChanged += OnOsColorValuesChanged;
        _osListenerTarget = platform;
    }

    private void DetachOsThemeListener()
    {
        if (_osListenerTarget is null) return;
        _osListenerTarget.ColorValuesChanged -= OnOsColorValuesChanged;
        _osListenerTarget = null;
    }

    /// <summary>
    /// Writes the seed into MaterialTheme's live palette so Material-templated controls follow the
    /// same colours every RemEx surface does (RemEx-prkot).
    /// </summary>
    /// <remarks>
    /// UI thread only — called from inside <see cref="ApplyCustomization"/>'s posted lambda.
    /// Null-tolerant on purpose: unit tests construct this service without a Material application
    /// (or any application), and a theme push with nowhere to land is a no-op, not a crash.
    /// </remarks>
    private static void PushSeedIntoMaterialTheme(Color primary, Color secondary)
    {
        try
        {
            if (Application.Current is not { } app) return;
            if (app.LocateMaterialTheme<Material.Styles.Themes.MaterialThemeBase>()
                is not Material.Styles.Themes.CustomMaterialTheme materialTheme) return;

            // The colour properties are what the theme re-applies on every light/dark flip; on their
            // own they land through a 100ms debounce timer, so CurrentTheme is written too, to apply now.
            materialTheme.PrimaryColor = primary;
            materialTheme.SecondaryColor = secondary;

            var theme = materialTheme.CurrentTheme.ToMutable();
            theme.SetPrimaryColor(primary);
            theme.SetSecondaryColor(secondary);
            materialTheme.CurrentTheme = theme;
        }
        catch (Exception ex)
        {
            // A palette that fails to reach Material's swatches leaves its controls on the last
            // colours rather than taking the theme system down mid-apply.
            Trace.TraceWarning($"ThemeService: could not push the seed into MaterialTheme — {ex.Message}");
        }
    }

    private void OnOsColorValuesChanged(object? sender, Avalonia.Platform.PlatformColorValues e)
        => HandleOsThemeVariant(e.ThemeVariant == Avalonia.Platform.PlatformThemeVariant.Light);

    /// <summary>
    /// Whether the last apply painted light, or null before the first apply. Compared against the
    /// OS's answer so an OS colour event that did not flip light/dark (accent colour, contrast,
    /// transparency toggles all raise the same event) skips the full apply (perf audit P3-51).
    /// </summary>
    private bool? _lastAppliedIsLight;

    /// <summary>The OS-colour-change path, split out of the event handler so a test can drive it.</summary>
    internal void HandleOsThemeVariant(bool osIsLight)
    {
        // Nothing the palette reads changed: the painted variant already matches the OS.
        if (_lastAppliedIsLight == osIsLight) return;

        // Re-run the whole apply rather than flipping the variant in place: the palette solve, the
        // theme variant, and every override key have to move together or the window paints a light
        // chrome under dark text. The settings guard means a listener that outlives a mode change
        // (the detach races the event) re-applies the pinned mode, which is a no-op repaint, not a
        // wrong one.
        // _userSettings FIRST, _lastApplied ONLY AS A FALLBACK (review HIGH, RemEx-w6c4s).
        // _lastApplied is what was PAINTED, which under an active hardware override is the
        // hardware-seeded clone, not what the user asked for. Re-applying that here fed the
        // override colour straight back through ApplyCustomization, whose first act is
        // `_userSettings = settings` — so an OS light/dark flip while sync was on quietly promoted
        // the hardware colour to "the user's seed", and turning sync off afterwards restored it
        // instead of the real one. The picker kept showing the real seed, so the swatch and the
        // window disagreed with nothing logged.
        // Re-applying _userSettings is not a behaviour change for the ordinary case: it rewrites
        // _userSettings with itself, and ApplyCustomization re-layers any live override on top,
        // so RemEx-zk5bc's OS-flip repaint is unchanged.
        var settings = _userSettings ?? _lastApplied;
        if (settings?.ThemeMode is not ThemeModes.System) return;
        ApplyCustomization(settings);
    }

    public void SetBaseTheme(AppTheme theme)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplyBaseThemeInternal(theme));
    }

    /// <summary>
    /// Applies the base theme synchronously on the current (UI) thread.
    /// Safe to call from <c>OnFrameworkInitializationCompleted</c> before the
    /// event loop starts, so the correct theme is loaded before any window is shown.
    /// </summary>
    public void ApplyThemeSync(AppTheme theme)
    {
        ApplyBaseThemeInternal(theme);
    }

    /// <summary>
    /// One post per dispatcher tick, not one per call (perf audit P1-3). A Personalize slider drag
    /// calls this on every tick — dozens before the dispatcher runs even one. Each used to post its
    /// own closure, so the queue backed up with full applies of settings already superseded by the
    /// time they ran. Now a call while a post is already queued just updates <see cref="_userSettings"/>
    /// and returns; the queued post reads it fresh when it runs, so a drag applies at most once per
    /// dispatcher tick and always lands on the latest value.
    /// </summary>
    private int _applyPostPending;

    public void ApplyCustomization(CustomizationSettings settings)
    {
        // Recorded BEFORE the post, synchronously: this is what a hardware override restores to,
        // and it must be the caller's own settings, never something this class computed.
        _userSettings = settings;

        if (Interlocked.Exchange(ref _applyPostPending, 1) != 0) return;
        PostToUiThread(() =>
        {
            // Reset before reading, not after: a settings change that lands while this callback is
            // already running must queue its own post rather than being silently absorbed by one
            // that already captured an older value.
            Interlocked.Exchange(ref _applyPostPending, 0);
            if (_userSettings is not { } latest) return;
            ApplyCustomizationCore(WithHardwareAccentOverride(latest));
        });
    }

    /// <summary>
    /// The one apply path — the ~56 resources the palette owns are generated and pushed here,
    /// nowhere else. Reached from <see cref="ApplyCustomization"/>, <see cref="ApplyHardwareAccent"/>
    /// and <see cref="ClearHardwareAccent"/>, all of which resolve to one EFFECTIVE
    /// <see cref="CustomizationSettings"/> — real settings, or real settings with the accent
    /// swapped for a hardware colour — before landing here (RemEx-w6c4s).
    /// </summary>
    /// <remarks>
    /// UI thread only in production, always reached through a posted lambda. Internal (not
    /// private) so a test can call it synchronously — this assembly has no Avalonia.Headless
    /// reference, so nothing pumps <c>Dispatcher.UIThread</c> and a posted callback never runs in
    /// a unit test. Every branch below is already null-tolerant on <c>Application.Current</c> for
    /// exactly that reason (see <see cref="PushSeedIntoMaterialTheme"/>'s remarks).
    /// </remarks>
    internal void ApplyCustomizationCore(CustomizationSettings settings)
    {
        // THE CATALOG RESOLVES THE ID, NOT THE ENUM. AppTheme is the list of structural theme
        // FILES, which is four; the preset gallery is longer than that and gets longer. Parsing
        // ThemeId through the enum meant every preset outside the four failed to parse, landed
        // in the branch below, and logged a warning about a preset that is perfectly valid.
        if (!SeedPresetCatalog.TryGet(settings.ThemeId, out var preset))
        {
            // An unrecognized theme id (typo'd/renamed preset, stale saved settings, etc.) must
            // never leave the app with no base theme applied. Log it so the gap is findable, and
            // fall back to the known-good default rather than silently doing nothing.
            Trace.TraceWarning(
                $"ThemeService.ApplyCustomization: unknown theme preset '{settings.ThemeId}' — falling back to {SeedPresetCatalog.DefaultId}.");
        }

        // RemEx-ap3pd: dictionary swap only here, deliberately NOT ApplyBaseThemeInternal. That
        // method also sets RequestedThemeVariant from the PRESET (Light only for SolarFlare, Dark
        // for the rest) — correct for its other two callers (SetBaseTheme / ApplyThemeSync), which
        // have no isLightTheme of their own to set it from. This path computes the real isLightTheme
        // from settings a few lines below and must be the ONLY place that assigns the variant here:
        // setting it from the preset first and then again from isLightTheme was a real double flip
        // whenever they disagreed (a dark preset in Light mode, or SolarFlare in Dark mode) — two
        // full ThemeVariant changes per apply, each re-resolving every variant-dependent resource.
        SwapBaseThemeDictionary(preset.BaseTheme);

        // ── Batch resource updates ──────────────────────────────────────
        // Build all new values first, then detach the override dictionary,
        // repopulate it (no change-notifications fire while detached), and
        // reattach — triggering exactly ONE ResourcesChanged notification
        // instead of one per key (~25 previously).
        var merged = Application.Current?.Resources.MergedDictionaries;
        merged?.Remove(_overrideResources);
        _overrideResources.Clear();

        SetResourceOverrideInternal("CardCornerRadius", new CornerRadius(settings.CornerRadius));
        SetResourceOverrideInternal("RemoteCardCornerRadius", new CornerRadius(settings.RemoteCardCornerRadius));
        // The last geometry key a preset dictionary used to carry (Monolith's 3px vs everyone
        // else's 1px). Now a setting, written by SelectTheme, overridden here the same way
        // CardCornerRadius already is (RemEx-bnz2x).
        SetResourceOverrideInternal("CardBorderThickness", new Thickness(settings.CardBorderThickness));
        SetResourceOverrideInternal("GlassOpacity", settings.GlassOpacity);
        SetResourceOverrideInternal("AppWindowOpacity", settings.AppWindowOpacity);
        SetResourceOverrideInternal("GlowStrength", settings.GlowStrength);

        // EVERY THEME IS A SEED NOW. The four presets are not four palettes any more, they are
        // four saved seeds; whichever one is selected, its AccentColor goes through M3 and the
        // result overrides the whole colour surface. Light/dark is a setting rather than a
        // property of the preset's name — see CustomizationSettings.UseLightPalette for why the
        // null case still answers the old question.
        // The preset's own mode is the pre-key answer: every id that could appear in a profile
        // written before UseLightPalette existed is one of the four homages, and only SolarFlare
        // carries IsLight = true. Reading it off the catalog rather than string-comparing one
        // name means a new light preset does not need this line edited to be light.
        // ThemeMode outranks the legacy chain; System asks the OS and re-applies on the
        // OS flipping, which is what the listener below arms (RemEx-zk5bc).
        var isLightTheme = ResolveIsLight(settings, preset, TryGetOsIsLight());

        _lastApplied = settings;
        _lastAppliedIsLight = isLightTheme;
        if (settings.ThemeMode is ThemeModes.System) AttachOsThemeListener();
        else DetachOsThemeListener();

        // The base theme file resolved a variant from the preset NAME. Now that light/dark is
        // its own setting, the variant has to follow the setting, or Material's own control
        // templates paint dark chrome underneath a light M3 palette.
        if (Application.Current is { } themedApp)
        {
            themedApp.RequestedThemeVariant = ResolveThemeVariant(isLightTheme);
        }

        // AN UNPARSEABLE SEED MUST NOT SKIP THE PALETTE, and until RemEx-07jij it quietly did.
        // The block below used to be the body of this TryParse with no else, so a bad accent left
        // every colour key on whatever the theme file happened to carry. That was survivable while
        // each preset carried its own complete palette; it stopped being survivable the moment the
        // four presets started sharing one DARK fallback, because RequestedThemeVariant is set
        // above OUTSIDE this check. A light preset with a bad seed would therefore paint Material's
        // light chrome under near-white RemEx text — unreadable, with no exception and no log.
        //
        // Falling back to the record's own default seed keeps the palette internally consistent
        // whatever the setting says, and the warning is what makes the bad value findable at all.
        if (!Color.TryParse(settings.AccentColor, out var accentColor))
        {
            Trace.TraceWarning(
                $"ThemeService.ApplyCustomization: unparseable accent '{settings.AccentColor}' — "
                + $"falling back to {FallbackAccentSeed}.");
            // TryParse RATHER THAN Parse, on a constant. Parse throws, and this runs inside a
            // Dispatcher.Post where a throw is an unhandled dispatcher exception - so the code
            // path that exists to stop a bad colour breaking the window would itself break the
            // window if the constant were ever edited to something unparseable. The literal
            // second branch makes that structurally impossible instead of merely unlikely.
            accentColor = Color.TryParse(FallbackAccentSeed, out var fallbackSeed)
                ? fallbackSeed
                : Color.FromRgb(0x6C, 0x4C, 0xFF);
        }

        // Normalised at the render boundary too, not only where the picker reads it: a profile at
        // the current schema can still carry a retired name (hand-edited, or written by a path
        // that skipped the 2→3 arm), and the engine's own fallback for "Spritz" is TonalSpot while
        // the picker would highlight Neutral. One function decides what a persisted string means.
        var palette = DynamicColorGenerator.Generate(
            accentColor,
            SchemeVariants.Normalize(settings.SchemeVariant),
            isDark: !isLightTheme,
            contrast: Math.Clamp(settings.ThemeContrast, -1.0, 1.0));

        // THE SEED REACHES MATERIAL'S OWN PALETTE TOO (RemEx-prkot). MaterialTheme dresses
        // every control template from its Primary/Secondary swatches; leaving those on the
        // App.axaml placeholders would make this a two-palette app — RemEx surfaces following
        // the seed while every Material control stays brand-purple, the exact failure the
        // component-library evaluation warned about. The scheme's primary and secondary roles, the
        // colours AccentPrimaryBrush and AccentHoverBrush carry, not the raw seed: a near-white
        // seed such as Chalk would otherwise put white slider tracks on a white page (L-023).
        // (BaseTheme="Inherit" follows RequestedThemeVariant set above, so light/dark and the
        // System mode's live OS-follow carry over without a second wire.)
        PushSeedIntoMaterialTheme(palette.Primary, palette.Secondary);

        SetResourceOverrideInternal("AccentPrimary", palette.Primary);
        SetResourceOverrideInternal("AccentPrimaryBrush", new SolidColorBrush(palette.Primary));
        SetResourceOverrideInternal("AccentHover", palette.Secondary);
        SetResourceOverrideInternal("AccentHoverBrush", new SolidColorBrush(palette.Secondary));
        SetResourceOverrideInternal("AccentPressed", palette.Tertiary);
        SetResourceOverrideInternal("AccentPressedBrush", new SolidColorBrush(palette.Tertiary));
        // PaletteTertiary/PaletteTertiaryBrush (RemEx-qljv: a chart series binding to "the tertiary role"
        // without coupling to a button's pressed state) used to be published here from palette.Tertiary.
        // They are now published once, below, from roles.Tertiary — the same value, since
        // palette.Tertiary is derived from roles.Tertiary in DynamicColorGenerator.Generate — as part of
        // the full 48-role block (RemEx-4kv0g.12), so the standalone pair was removed rather than kept
        // as a second, redundant write of the same key.

        // EVERY COMPOSE-EXPOSED M3 ROLE, UNDER ITS OWN NAME (RemEx-4kv0g.12, spec § 2). The ~50 legacy keys above are the
        // role contract views bind to today; these are the vocabulary spec B binds to. Literal keys on purpose:
        // ThemeKeyCoverageTests and MaterialRoleKeysTests read this file with a regex, and a loop would hide them.
        var roles = palette.Roles;
        SetResourceOverrideInternal("PalettePrimary", ToColor(roles.Primary));
        SetResourceOverrideInternal("PalettePrimaryBrush", new SolidColorBrush(ToColor(roles.Primary)));
        SetResourceOverrideInternal("PaletteOnPrimary", ToColor(roles.OnPrimary));
        SetResourceOverrideInternal("PaletteOnPrimaryBrush", new SolidColorBrush(ToColor(roles.OnPrimary)));
        SetResourceOverrideInternal("PalettePrimaryContainer", ToColor(roles.PrimaryContainer));
        SetResourceOverrideInternal("PalettePrimaryContainerBrush", new SolidColorBrush(ToColor(roles.PrimaryContainer)));
        SetResourceOverrideInternal("PaletteOnPrimaryContainer", ToColor(roles.OnPrimaryContainer));
        SetResourceOverrideInternal("PaletteOnPrimaryContainerBrush", new SolidColorBrush(ToColor(roles.OnPrimaryContainer)));
        SetResourceOverrideInternal("PaletteInversePrimary", ToColor(roles.InversePrimary));
        SetResourceOverrideInternal("PaletteInversePrimaryBrush", new SolidColorBrush(ToColor(roles.InversePrimary)));
        SetResourceOverrideInternal("PaletteSecondary", ToColor(roles.Secondary));
        SetResourceOverrideInternal("PaletteSecondaryBrush", new SolidColorBrush(ToColor(roles.Secondary)));
        SetResourceOverrideInternal("PaletteOnSecondary", ToColor(roles.OnSecondary));
        SetResourceOverrideInternal("PaletteOnSecondaryBrush", new SolidColorBrush(ToColor(roles.OnSecondary)));
        SetResourceOverrideInternal("PaletteSecondaryContainer", ToColor(roles.SecondaryContainer));
        SetResourceOverrideInternal("PaletteSecondaryContainerBrush", new SolidColorBrush(ToColor(roles.SecondaryContainer)));
        SetResourceOverrideInternal("PaletteOnSecondaryContainer", ToColor(roles.OnSecondaryContainer));
        SetResourceOverrideInternal("PaletteOnSecondaryContainerBrush", new SolidColorBrush(ToColor(roles.OnSecondaryContainer)));
        SetResourceOverrideInternal("PaletteTertiary", ToColor(roles.Tertiary));
        SetResourceOverrideInternal("PaletteTertiaryBrush", new SolidColorBrush(ToColor(roles.Tertiary)));
        SetResourceOverrideInternal("PaletteOnTertiary", ToColor(roles.OnTertiary));
        SetResourceOverrideInternal("PaletteOnTertiaryBrush", new SolidColorBrush(ToColor(roles.OnTertiary)));
        SetResourceOverrideInternal("PaletteTertiaryContainer", ToColor(roles.TertiaryContainer));
        SetResourceOverrideInternal("PaletteTertiaryContainerBrush", new SolidColorBrush(ToColor(roles.TertiaryContainer)));
        SetResourceOverrideInternal("PaletteOnTertiaryContainer", ToColor(roles.OnTertiaryContainer));
        SetResourceOverrideInternal("PaletteOnTertiaryContainerBrush", new SolidColorBrush(ToColor(roles.OnTertiaryContainer)));
        SetResourceOverrideInternal("PaletteBackground", ToColor(roles.Background));
        SetResourceOverrideInternal("PaletteBackgroundBrush", new SolidColorBrush(ToColor(roles.Background)));
        SetResourceOverrideInternal("PaletteOnBackground", ToColor(roles.OnBackground));
        SetResourceOverrideInternal("PaletteOnBackgroundBrush", new SolidColorBrush(ToColor(roles.OnBackground)));
        SetResourceOverrideInternal("PaletteSurface", ToColor(roles.Surface));
        SetResourceOverrideInternal("PaletteSurfaceBrush", new SolidColorBrush(ToColor(roles.Surface)));
        SetResourceOverrideInternal("PaletteOnSurface", ToColor(roles.OnSurface));
        SetResourceOverrideInternal("PaletteOnSurfaceBrush", new SolidColorBrush(ToColor(roles.OnSurface)));
        SetResourceOverrideInternal("PaletteSurfaceVariant", ToColor(roles.SurfaceVariant));
        SetResourceOverrideInternal("PaletteSurfaceVariantBrush", new SolidColorBrush(ToColor(roles.SurfaceVariant)));
        SetResourceOverrideInternal("PaletteOnSurfaceVariant", ToColor(roles.OnSurfaceVariant));
        SetResourceOverrideInternal("PaletteOnSurfaceVariantBrush", new SolidColorBrush(ToColor(roles.OnSurfaceVariant)));
        SetResourceOverrideInternal("PaletteSurfaceTint", ToColor(roles.SurfaceTint));
        SetResourceOverrideInternal("PaletteSurfaceTintBrush", new SolidColorBrush(ToColor(roles.SurfaceTint)));
        SetResourceOverrideInternal("PaletteInverseSurface", ToColor(roles.InverseSurface));
        SetResourceOverrideInternal("PaletteInverseSurfaceBrush", new SolidColorBrush(ToColor(roles.InverseSurface)));
        SetResourceOverrideInternal("PaletteInverseOnSurface", ToColor(roles.InverseOnSurface));
        SetResourceOverrideInternal("PaletteInverseOnSurfaceBrush", new SolidColorBrush(ToColor(roles.InverseOnSurface)));
        SetResourceOverrideInternal("PaletteError", ToColor(roles.Error));
        SetResourceOverrideInternal("PaletteErrorBrush", new SolidColorBrush(ToColor(roles.Error)));
        SetResourceOverrideInternal("PaletteOnError", ToColor(roles.OnError));
        SetResourceOverrideInternal("PaletteOnErrorBrush", new SolidColorBrush(ToColor(roles.OnError)));
        SetResourceOverrideInternal("PaletteErrorContainer", ToColor(roles.ErrorContainer));
        SetResourceOverrideInternal("PaletteErrorContainerBrush", new SolidColorBrush(ToColor(roles.ErrorContainer)));
        SetResourceOverrideInternal("PaletteOnErrorContainer", ToColor(roles.OnErrorContainer));
        SetResourceOverrideInternal("PaletteOnErrorContainerBrush", new SolidColorBrush(ToColor(roles.OnErrorContainer)));
        SetResourceOverrideInternal("PaletteOutline", ToColor(roles.Outline));
        SetResourceOverrideInternal("PaletteOutlineBrush", new SolidColorBrush(ToColor(roles.Outline)));
        SetResourceOverrideInternal("PaletteOutlineVariant", ToColor(roles.OutlineVariant));
        SetResourceOverrideInternal("PaletteOutlineVariantBrush", new SolidColorBrush(ToColor(roles.OutlineVariant)));
        SetResourceOverrideInternal("PaletteScrim", ToColor(roles.Scrim));
        SetResourceOverrideInternal("PaletteScrimBrush", new SolidColorBrush(ToColor(roles.Scrim)));
        SetResourceOverrideInternal("PaletteSurfaceBright", ToColor(roles.SurfaceBright));
        SetResourceOverrideInternal("PaletteSurfaceBrightBrush", new SolidColorBrush(ToColor(roles.SurfaceBright)));
        SetResourceOverrideInternal("PaletteSurfaceDim", ToColor(roles.SurfaceDim));
        SetResourceOverrideInternal("PaletteSurfaceDimBrush", new SolidColorBrush(ToColor(roles.SurfaceDim)));
        SetResourceOverrideInternal("PaletteSurfaceContainer", ToColor(roles.SurfaceContainer));
        SetResourceOverrideInternal("PaletteSurfaceContainerBrush", new SolidColorBrush(ToColor(roles.SurfaceContainer)));
        SetResourceOverrideInternal("PaletteSurfaceContainerHigh", ToColor(roles.SurfaceContainerHigh));
        SetResourceOverrideInternal("PaletteSurfaceContainerHighBrush", new SolidColorBrush(ToColor(roles.SurfaceContainerHigh)));
        SetResourceOverrideInternal("PaletteSurfaceContainerHighest", ToColor(roles.SurfaceContainerHighest));
        SetResourceOverrideInternal("PaletteSurfaceContainerHighestBrush", new SolidColorBrush(ToColor(roles.SurfaceContainerHighest)));
        SetResourceOverrideInternal("PaletteSurfaceContainerLow", ToColor(roles.SurfaceContainerLow));
        SetResourceOverrideInternal("PaletteSurfaceContainerLowBrush", new SolidColorBrush(ToColor(roles.SurfaceContainerLow)));
        SetResourceOverrideInternal("PaletteSurfaceContainerLowest", ToColor(roles.SurfaceContainerLowest));
        SetResourceOverrideInternal("PaletteSurfaceContainerLowestBrush", new SolidColorBrush(ToColor(roles.SurfaceContainerLowest)));
        SetResourceOverrideInternal("PalettePrimaryFixed", ToColor(roles.PrimaryFixed));
        SetResourceOverrideInternal("PalettePrimaryFixedBrush", new SolidColorBrush(ToColor(roles.PrimaryFixed)));
        SetResourceOverrideInternal("PalettePrimaryFixedDim", ToColor(roles.PrimaryFixedDim));
        SetResourceOverrideInternal("PalettePrimaryFixedDimBrush", new SolidColorBrush(ToColor(roles.PrimaryFixedDim)));
        SetResourceOverrideInternal("PaletteOnPrimaryFixed", ToColor(roles.OnPrimaryFixed));
        SetResourceOverrideInternal("PaletteOnPrimaryFixedBrush", new SolidColorBrush(ToColor(roles.OnPrimaryFixed)));
        SetResourceOverrideInternal("PaletteOnPrimaryFixedVariant", ToColor(roles.OnPrimaryFixedVariant));
        SetResourceOverrideInternal("PaletteOnPrimaryFixedVariantBrush", new SolidColorBrush(ToColor(roles.OnPrimaryFixedVariant)));
        SetResourceOverrideInternal("PaletteSecondaryFixed", ToColor(roles.SecondaryFixed));
        SetResourceOverrideInternal("PaletteSecondaryFixedBrush", new SolidColorBrush(ToColor(roles.SecondaryFixed)));
        SetResourceOverrideInternal("PaletteSecondaryFixedDim", ToColor(roles.SecondaryFixedDim));
        SetResourceOverrideInternal("PaletteSecondaryFixedDimBrush", new SolidColorBrush(ToColor(roles.SecondaryFixedDim)));
        SetResourceOverrideInternal("PaletteOnSecondaryFixed", ToColor(roles.OnSecondaryFixed));
        SetResourceOverrideInternal("PaletteOnSecondaryFixedBrush", new SolidColorBrush(ToColor(roles.OnSecondaryFixed)));
        SetResourceOverrideInternal("PaletteOnSecondaryFixedVariant", ToColor(roles.OnSecondaryFixedVariant));
        SetResourceOverrideInternal("PaletteOnSecondaryFixedVariantBrush", new SolidColorBrush(ToColor(roles.OnSecondaryFixedVariant)));
        SetResourceOverrideInternal("PaletteTertiaryFixed", ToColor(roles.TertiaryFixed));
        SetResourceOverrideInternal("PaletteTertiaryFixedBrush", new SolidColorBrush(ToColor(roles.TertiaryFixed)));
        SetResourceOverrideInternal("PaletteTertiaryFixedDim", ToColor(roles.TertiaryFixedDim));
        SetResourceOverrideInternal("PaletteTertiaryFixedDimBrush", new SolidColorBrush(ToColor(roles.TertiaryFixedDim)));
        SetResourceOverrideInternal("PaletteOnTertiaryFixed", ToColor(roles.OnTertiaryFixed));
        SetResourceOverrideInternal("PaletteOnTertiaryFixedBrush", new SolidColorBrush(ToColor(roles.OnTertiaryFixed)));
        SetResourceOverrideInternal("PaletteOnTertiaryFixedVariant", ToColor(roles.OnTertiaryFixedVariant));
        SetResourceOverrideInternal("PaletteOnTertiaryFixedVariantBrush", new SolidColorBrush(ToColor(roles.OnTertiaryFixedVariant)));

        // Published so SparklineControl's dim-on-collapse step (RemEx-n2kv0) can scale its opacity
        // floor by the same contrast the picker sets, rather than guessing a single fixed dim for
        // every contrast level. Raw [-1, 1] level, not a derived colour - same shape as the other
        // settings-derived numeric resources (GlassOpacity, GlowStrength) above.
        var contrastLevel = Math.Clamp(settings.ThemeContrast, -1.0, 1.0);
        SetResourceOverrideInternal("ThemeContrastLevel", contrastLevel);

        // The Aurora mesh's own set, following the SAME light/dark answer the palette does, so
        // System mode flips it with the OS (spec section 6).
        var aurora = DynamicColorGenerator.AuroraColors(accentColor, SchemeVariants.Normalize(settings.SchemeVariant), isLightTheme);
        SetResourceOverrideInternal("AuroraPrimary", aurora.Primary);
        SetResourceOverrideInternal("AuroraSecondary", aurora.Secondary);
        SetResourceOverrideInternal("AuroraTertiary", aurora.Tertiary);

        SetResourceOverrideInternal("GlassBaseDark", palette.Surface);
        SetResourceOverrideInternal("GlassBaseDarkBrush", new SolidColorBrush(palette.Surface));

        // The tray flyout popup's OWN glass (Flyout D2 .1, RemEx-4kv0g.18.5) - independent of the
        // canvas cards' GlassOpacity below, per Connor's decision (2026-09-13): popup opacity
        // affects the popup chrome only, cards keep the app's own Card Opacity. Same colour
        // GlassBaseDarkBrush uses (palette.Surface); only the alpha differs, driven by
        // FlyoutOpacity instead of GlassOpacity. Default 1.0 reproduces GlassBaseDarkBrush's
        // previously-opaque alpha exactly, so an unmigrated profile's popup looks unchanged.
        byte flyoutAlpha = (byte)Math.Round(Math.Clamp(settings.FlyoutOpacity, 0.0, 1.0) * 255);
        SetResourceOverrideInternal("FlyoutGlassBrush", new SolidColorBrush(WithAlpha(palette.Surface, flyoutAlpha)));

        SetResourceOverrideInternal("GlassBaseMedium", palette.SurfaceVariant);
        SetResourceOverrideInternal("GlassBaseMediumBrush", new SolidColorBrush(palette.SurfaceVariant));
        SetResourceOverrideInternal("TextPrimary", palette.OnSurface);
        SetResourceOverrideInternal("TextPrimaryBrush", new SolidColorBrush(palette.OnSurface));
        SetResourceOverrideInternal("TextSecondary", palette.OnSurfaceVariant);
        SetResourceOverrideInternal("TextSecondaryBrush", new SolidColorBrush(palette.OnSurfaceVariant));
        SetResourceOverrideInternal("CardBackground", palette.SurfaceContainer);
        SetResourceOverrideInternal("CardBackgroundHover", palette.SurfaceContainerHigh);

        // Apply card opacity: GlassOpacity controls how transparent the card surfaces are.
        byte cardAlpha = (byte)Math.Round(Math.Clamp(settings.GlassOpacity, 0.05, 1.0) * 255);
        var cardColor = Color.FromArgb(cardAlpha, palette.SurfaceContainer.R, palette.SurfaceContainer.G, palette.SurfaceContainer.B);
        var cardHoverColor = Color.FromArgb((byte)Math.Min(cardAlpha + 30, 255), palette.SurfaceContainerHigh.R, palette.SurfaceContainerHigh.G, palette.SurfaceContainerHigh.B);
        SetResourceOverrideInternal("CardBackgroundBrush", new SolidColorBrush(cardColor));
        SetResourceOverrideInternal("CardBackgroundHoverBrush", new SolidColorBrush(cardHoverColor));
        CardSurface.Instance.Color = palette.SurfaceContainer;
        SetResourceOverrideInternal("CardBorder", palette.Outline);
        SetResourceOverrideInternal("CardBorderBrush", new SolidColorBrush(palette.Outline));

        // Spec B (RemEx-4kv0g.3): per-family card resources. The body follows GlassOpacity down to
        // fully clear (0); ink, plates and series keep their own alpha so a clear card stays legible.
        var cardBodyAlpha = (byte)Math.Round(Math.Clamp(settings.GlassOpacity, 0.0, 1.0) * 255);

        var primaryContainer = ToColor(roles.PrimaryContainer);
        var onPrimaryContainer = ToColor(roles.OnPrimaryContainer);
        var (primaryInk, primaryFill) = CardSurface.FamilyColors(primaryContainer, onPrimaryContainer, palette.Surface, cardBodyAlpha);
        SetResourceOverrideInternal("CardBodyPrimaryBrush", new SolidColorBrush(WithAlpha(primaryFill, cardBodyAlpha)));
        SetResourceOverrideInternal("CardPlatePrimaryBrush", new SolidColorBrush(WithAlpha(primaryFill, 217)));   // 0.85
        SetResourceOverrideInternal("CardInkPrimaryBrush", new SolidColorBrush(primaryInk));
        SetResourceOverrideInternal("CardInkDimPrimaryBrush", new SolidColorBrush(WithAlpha(primaryInk, 217))); // 0.85: at 0.70 a unit on its plate fell under 3:1 on light palettes (L-010)
        SetResourceOverrideInternal("CardSeriesPrimary", ToColor(roles["primary"]));
        SetResourceOverrideInternal("CardSeriesPrimaryBrush", new SolidColorBrush(ToColor(roles["primary"])));
        SetResourceOverrideInternal("CardSeriesTwoPrimary", ToColor(roles[SensorFamilies.SeriesTwoRole(SensorFamily.Primary, roles)]));
        SetResourceOverrideInternal("CardSeriesTwoPrimaryBrush", new SolidColorBrush(ToColor(roles[SensorFamilies.SeriesTwoRole(SensorFamily.Primary, roles)])));

        var secondaryContainer = ToColor(roles.SecondaryContainer);
        var onSecondaryContainer = ToColor(roles.OnSecondaryContainer);
        var (secondaryInk, secondaryFill) = CardSurface.FamilyColors(secondaryContainer, onSecondaryContainer, palette.Surface, cardBodyAlpha);
        SetResourceOverrideInternal("CardBodySecondaryBrush", new SolidColorBrush(WithAlpha(secondaryFill, cardBodyAlpha)));
        SetResourceOverrideInternal("CardPlateSecondaryBrush", new SolidColorBrush(WithAlpha(secondaryFill, 217)));
        SetResourceOverrideInternal("CardInkSecondaryBrush", new SolidColorBrush(secondaryInk));
        SetResourceOverrideInternal("CardInkDimSecondaryBrush", new SolidColorBrush(WithAlpha(secondaryInk, 217)));
        SetResourceOverrideInternal("CardSeriesSecondary", ToColor(roles["secondary"]));
        SetResourceOverrideInternal("CardSeriesSecondaryBrush", new SolidColorBrush(ToColor(roles["secondary"])));
        SetResourceOverrideInternal("CardSeriesTwoSecondary", ToColor(roles[SensorFamilies.SeriesTwoRole(SensorFamily.Secondary, roles)]));
        SetResourceOverrideInternal("CardSeriesTwoSecondaryBrush", new SolidColorBrush(ToColor(roles[SensorFamilies.SeriesTwoRole(SensorFamily.Secondary, roles)])));

        var tertiaryContainer = ToColor(roles.TertiaryContainer);
        var onTertiaryContainer = ToColor(roles.OnTertiaryContainer);
        var (tertiaryInk, tertiaryFill) = CardSurface.FamilyColors(tertiaryContainer, onTertiaryContainer, palette.Surface, cardBodyAlpha);
        SetResourceOverrideInternal("CardBodyTertiaryBrush", new SolidColorBrush(WithAlpha(tertiaryFill, cardBodyAlpha)));
        SetResourceOverrideInternal("CardPlateTertiaryBrush", new SolidColorBrush(WithAlpha(tertiaryFill, 217)));
        SetResourceOverrideInternal("CardInkTertiaryBrush", new SolidColorBrush(tertiaryInk));
        SetResourceOverrideInternal("CardInkDimTertiaryBrush", new SolidColorBrush(WithAlpha(tertiaryInk, 217)));
        SetResourceOverrideInternal("CardSeriesTertiary", ToColor(roles["tertiary"]));
        SetResourceOverrideInternal("CardSeriesTertiaryBrush", new SolidColorBrush(ToColor(roles["tertiary"])));
        SetResourceOverrideInternal("CardSeriesTwoTertiary", ToColor(roles[SensorFamilies.SeriesTwoRole(SensorFamily.Tertiary, roles)]));
        SetResourceOverrideInternal("CardSeriesTwoTertiaryBrush", new SolidColorBrush(ToColor(roles[SensorFamilies.SeriesTwoRole(SensorFamily.Tertiary, roles)])));

        var surfaceContainerHigh = ToColor(roles.SurfaceContainerHigh);
        var onSurface = ToColor(roles.OnSurface);
        var (neutralInk, neutralFill) = CardSurface.FamilyColors(surfaceContainerHigh, onSurface, palette.Surface, cardBodyAlpha);
        SetResourceOverrideInternal("CardBodyNeutralBrush", new SolidColorBrush(WithAlpha(neutralFill, cardBodyAlpha)));
        SetResourceOverrideInternal("CardPlateNeutralBrush", new SolidColorBrush(WithAlpha(neutralFill, 217)));
        SetResourceOverrideInternal("CardInkNeutralBrush", new SolidColorBrush(neutralInk));
        SetResourceOverrideInternal("CardInkDimNeutralBrush", new SolidColorBrush(WithAlpha(neutralInk, 217)));
        SetResourceOverrideInternal("CardSeriesNeutral", ToColor(roles["outline"]));
        SetResourceOverrideInternal("CardSeriesNeutralBrush", new SolidColorBrush(ToColor(roles["outline"])));
        SetResourceOverrideInternal("CardSeriesTwoNeutral", ToColor(roles[SensorFamilies.SeriesTwoRole(SensorFamily.Neutral, roles)]));
        SetResourceOverrideInternal("CardSeriesTwoNeutralBrush", new SolidColorBrush(ToColor(roles[SensorFamilies.SeriesTwoRole(SensorFamily.Neutral, roles)])));

        // Popup surfaces (RemEx-mmrgc's neighbour, no bead — Connor reported this live).
        // Material.Avalonia's ComboBox.axaml wraps its dropdown in an un-Themed controls:Card,
        // which resolves App.axaml's app-wide {x:Type material:Card} override and so paints
        // with CardBackgroundBrush; ContextMenu.axaml and MenuFlyoutPresenter.axaml both set
        // their own Background from MaterialCardBackgroundBrush, which App.axaml points at this
        // same brush for the same reason. A Card Opacity of 0 therefore made every dropdown as
        // transparent — and as unreadable — as the cards. Popups get their own alpha here,
        // floored at PopupOpacityFloor so they never go below readable no matter how low the
        // slider is, while still tracking it (like a card does) above that floor.
        byte popupAlpha = Math.Max(cardAlpha, (byte)Math.Round(PopupOpacityFloor * 255));
        var popupColor = Color.FromArgb(popupAlpha, palette.SurfaceContainer.R, palette.SurfaceContainer.G, palette.SurfaceContainer.B);
        SetResourceOverrideInternal("PopupSurfaceBrush", new SolidColorBrush(popupColor));

        // De-emphasised text. M3 has no "muted" role; Outline is the role it has for
        // exactly this job, and it lands where the hand-authored greys already were.
        SetResourceOverrideInternal("TextMuted", palette.Outline);
        SetResourceOverrideInternal("TextMutedBrush", new SolidColorBrush(palette.Outline));

        // ── Semantic fills and the text that sits ON them ────────────────────────────
        // THESE FOUR FOREGROUNDS USED TO BE HAND-MEASURED HEX, one per theme, each with a
        // comment recording the ratio it was chosen for. They are M3 "on" roles now, which
        // is the same guarantee arrived at by construction instead of by hand: the
        // generator walks each one along its own tonal palette until it clears its target
        // against the exact fill it will be drawn on. Retuning a fill can no longer strand
        // its foreground, because the foreground is derived from the fill.
        SetResourceOverrideInternal("SystemError", palette.Error);
        SetResourceOverrideInternal("SystemErrorBrush", new SolidColorBrush(palette.Error));
        SetResourceOverrideInternal("ErrorForegroundBrush", new SolidColorBrush(palette.OnError));
        SetResourceOverrideInternal("SystemErrorBackgroundBrush", new SolidColorBrush(palette.Error) { Opacity = 0.15 });
        SetResourceOverrideInternal("SystemErrorBackgroundHoverBrush", new SolidColorBrush(palette.Error) { Opacity = 0.22 });

        SetResourceOverrideInternal("SystemSuccess", palette.Success);
        SetResourceOverrideInternal("SystemSuccessBrush", new SolidColorBrush(palette.Success));
        SetResourceOverrideInternal("SuccessForegroundBrush", new SolidColorBrush(palette.OnSuccess));
        SetResourceOverrideInternal("SystemSuccessBackgroundBrush", new SolidColorBrush(palette.Success) { Opacity = 0.15 });
        SetResourceOverrideInternal("SystemSuccessBackgroundHoverBrush", new SolidColorBrush(palette.Success) { Opacity = 0.22 });

        SetResourceOverrideInternal("SystemWarning", palette.Warning);
        SetResourceOverrideInternal("SystemWarningBrush", new SolidColorBrush(palette.Warning));
        SetResourceOverrideInternal("WarningForegroundBrush", new SolidColorBrush(palette.OnWarning));
        SetResourceOverrideInternal("SystemWarningBackgroundBrush", new SolidColorBrush(palette.Warning) { Opacity = 0.15 });

        // Text on an accent-filled surface, and text on a 15%/22% TINT. They are different
        // answers and always have been: the tint is mostly surface, so what reads on it is
        // whatever reads on the surface — OnSurface — not what reads on the solid fill.
        SetResourceOverrideInternal("AccentForegroundBrush", new SolidColorBrush(palette.OnPrimary));
        SetResourceOverrideInternal("ErrorTintForegroundBrush", new SolidColorBrush(palette.OnSurface));

        // ── The shell backdrop ───────────────────────────────────────────────────────
        // The gradient BRUSH has to be replaced, not just its three Color keys: the theme
        // dictionaries bind their gradient stops with StaticResource, which resolves once
        // and never hears about an override.
        SetResourceOverrideInternal("BackgroundGradientStart", palette.BackgroundStart);
        SetResourceOverrideInternal("BackgroundGradientMid", palette.BackgroundMid);
        SetResourceOverrideInternal("BackgroundGradientEnd", palette.BackgroundEnd);
        SetResourceOverrideInternal("BackgroundGradientBrush", new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
                {
                    new GradientStop(palette.BackgroundStart, 0),
                    new GradientStop(palette.BackgroundMid, 0.5),
                    new GradientStop(palette.BackgroundEnd, 1),
                },
        });

        // Scrims. Both are "darken what is behind me", so both take the darkest neutral the
        // palette has rather than a literal black — on a light palette a pure-black scrim
        // reads as a hole, and BackgroundEnd is already white there.
        var scrim = isLightTheme ? palette.OnSurface : palette.BackgroundEnd;
        SetResourceOverrideInternal("GlassOverlayBrush",
            new SolidColorBrush(Color.FromArgb(0x33, scrim.R, scrim.G, scrim.B)));
        SetResourceOverrideInternal("OverlayBackdropBrush",
            new SolidColorBrush(Color.FromArgb(0xE6, palette.Surface.R, palette.Surface.G, palette.Surface.B)));

        // WinUI-name alias. It is CardBackground under another key, and it has to be
        // overridden explicitly for the same StaticResource reason as the gradient above.
        SetResourceOverrideInternal("SystemControlBackgroundListLowBrush", new SolidColorBrush(cardColor));

        // Override Material theme's SystemAccentColor so native controls (Button, Slider,
        // ToggleSwitch, ComboBox, TextBox focus ring, etc.) pick up M3 colors.
        SetResourceOverrideInternal("SystemAccentColor", palette.Primary);
        SetResourceOverrideInternal("SystemAccentColorLight1", palette.Secondary);
        SetResourceOverrideInternal("SystemAccentColorLight2", palette.OnPrimaryContainer);
        SetResourceOverrideInternal("SystemAccentColorLight3", palette.Tertiary);
        SetResourceOverrideInternal("SystemAccentColorDark1", palette.PrimaryContainer);
        SetResourceOverrideInternal("SystemAccentColorDark2", palette.SurfaceContainerHigh);
        SetResourceOverrideInternal("SystemAccentColorDark3", palette.Surface);

        // ELEVATION RAMP, tinted with the current accent colour (RemEx-qbzl1).
        // Three ordered levels replace the old CardShadow/CardHoverShadow pair, which named
        // two steps after the one control that consumed them. Every raised surface — Card,
        // dialog, app bar — now asks for a LEVEL, so the depth language stays consistent when
        // a later phase raises something new.
        //
        // The accent glow rides on top of the black drop shadow and its intensity follows the
        // GlowStrength slider (0 = drop shadow only). That is why RemEx cannot use Material's
        // ShadowAssist.ShadowDepth for cards: ShadowProvider hands back a FIXED black shadow
        // and writes it as a LOCAL value on the template border, which outranks any style —
        // there is no seam to push a themed, user-scaled glow through. RemEx owns the Card
        // ControlTheme (App.axaml) precisely so these keys reach the surface instead.
        var p = palette.Primary;
        double glow = Math.Clamp(settings.GlowStrength, 0, 30);

        // Blur/offset/alpha grow monotonically with the level; the glow scales with them so a
        // level-3 lift reads as further off the page than a level-1 card at the same slider
        // setting. Ratios follow Material's Depth1..Depth3 ordering, softened for glass.
        BoxShadows Elevation(double blur, double offsetY, byte dropAlpha, double glowScale)
        {
            var drop = new BoxShadow
            {
                Blur = blur,
                Spread = 0,
                OffsetY = offsetY,
                Color = Color.FromArgb(dropAlpha, 0, 0, 0)
            };

            if (glow <= 0.5)
            {
                return new BoxShadows(drop);
            }

            return new BoxShadows(drop, new[]
            {
                    new BoxShadow
                    {
                        Blur = glow * 1.6 * glowScale,
                        Spread = glow * 0.15 * glowScale,
                        OffsetX = 0,
                        OffsetY = 0,
                        Color = Color.FromArgb(
                            (byte)Math.Clamp(0x30 + glow * 6, 0, 255), p.R, p.G, p.B)
                    }
                });
        }

        SetResourceOverrideInternal("Elevation1Shadow", Elevation(24, 6, 0x40, 1.0));
        SetResourceOverrideInternal("Elevation2Shadow", Elevation(34, 9, 0x50, 1.15));
        SetResourceOverrideInternal("Elevation3Shadow", Elevation(48, 12, 0x60, 1.3));

        // Alert pulse glow (RemEx-8wpvr.4): same class of override as the Elevation shadows
        // above — a BoxShadows value has to carry its colour as a literal component (a
        // BoxShadows string/struct is one opaque value; nothing inside it can be a
        // DynamicResource), so it is pushed from the palette here exactly like ElevationNShadow
        // is, rather than left as the FallbackPalette's hardcoded colour. Blur 40 / spread 0 /
        // offset 0 matches the pre-first-apply fallback declared in FallbackPalette.axaml.
        SetResourceOverrideInternal("AlertGlowShadow", new BoxShadows(new BoxShadow
        {
            OffsetX = 0,
            OffsetY = 0,
            Blur = 40,
            Spread = 0,
            Color = palette.Error
        }));

        SetResourceOverrideInternal("CanvasBackgroundType", settings.BackgroundMaterial);

        // Live-themeable typography (font picker). Set directly on the application's root
        // resources — NOT the merged override dictionary — because App.axaml defines
        // PageTitleFontFamily as an OWN key, and a dictionary's own keys take precedence over its
        // merged dictionaries (a merged override would be shadowed and never apply). Writing the
        // own key in place still raises ResourcesChanged, so DynamicResource re-resolves live.
        // Guarded so a malformed/unresolvable persisted or system font string can never crash.
        if (Application.Current is { } app)
        {
            // Perf audit P2-14: these are OWN keys on Application.Resources (see the remark just
            // above for why they can't move into the batched override dictionary), so each
            // unconditional assignment fired its OWN ResourcesChanged
            // notification, on every apply, even when the value was identical to what was already
            // there — a colour/opacity/radius-only slider tick still rewrote every font key and
            // UiScale. SetOwnResourceIfChanged skips the write (and its notification) when the
            // resolved value already equals what's in place.

            // Resolve each font through a guard that force-loads the glyph typeface and falls back to
            // the App.axaml default if it can't be materialized. A bad avares URI or a font the
            // platform can't load otherwise throws at RENDER time (outside any try/catch here), which
            // freezes the UI thread — so validation must happen now, before the resource is assigned.
            // An unset subtitle font follows the title font (RemEx-n6csl): the field is null in every
            // profile written before it existed, and page-subtitle used the title font until then.
            _configuredTitleFont = settings.PageTitleFontFamily;
            _configuredSubtitleFont = PageDisplayFontRule.SubtitleFont(settings.PageSubtitleFontFamily, settings.PageTitleFontFamily);
            ApplyPageDisplayFonts(app);

            SetOwnResourceIfChanged(app.Resources, "BodyFontFamily", SystemFontService.ResolveFontOrDefault(
                settings.BodyFontFamily, "avares://Avalonia.Fonts.Inter/Assets#Inter"));

            // MIRRORED INTO MATERIAL'S KEY (RemEx-prkot): MaterialTheme sets FontFamily on
            // Window AND on popup roots through MaterialDesignFonts, so the font picker has to
            // land there too or every tooltip, flyout and context menu stays on the previous
            // body font while the windows change — the popup half of the audit's §3 trap.
            SetOwnResourceIfChanged(app.Resources, "MaterialDesignFonts", app.Resources["BodyFontFamily"]!);

            // Overall UI scale — clamped to a safe, legible range so the shell can't be shrunk into
            // illegibility or blown up past the window. Consumed by the shell's layout transform.
            SetOwnResourceIfChanged(app.Resources, "UiScale",
                settings.UiScale <= 0 ? 1.0 : Math.Clamp(settings.UiScale, 0.85, 1.3));
        }

        // Personalize → Text (RemEx-jt6w5): sizes, weights, the legibility halo and the sensor-title
        // backdrop, resolved from the SAME settings and the SAME surface colour as the palette above,
        // so the halo contrasts with the text by construction: near-black in Dark, near-white in Light.
        Typography.Apply(TypographySettings.Normalize(settings.Typography), palette.Surface);

        // Reattach the override dictionary — fires one ResourcesChanged for all updates.
        merged?.Add(_overrideResources);

        CustomizationApplied?.Invoke(settings);
    }

    /// <summary>
    /// Layers the live hardware override onto <paramref name="settings"/>'s <c>AccentColor</c>,
    /// when one is active. Returns <paramref name="settings"/> unchanged otherwise. Never mutates
    /// its argument — <c>CustomizationSettings</c> is a record, so this returns a NEW instance via
    /// <c>with</c>; the caller's own copy (and anything built from it, including what gets saved)
    /// is untouched either way.
    /// </summary>
    /// <remarks>Internal so a test can compute the same effective settings production would post,
    /// without needing a pumped dispatcher to observe it.</remarks>
    internal CustomizationSettings WithHardwareAccentOverride(CustomizationSettings settings) =>
        _hardwareAccentOverride is { } hw ? settings with { AccentColor = ToHexSeed(hw) } : settings;

    /// <summary>6-digit hex, matching the shape every other seed in this file is written as
    /// (<see cref="FallbackAccentSeed"/>, <c>CustomizationSettings.AccentColor</c>'s default). The
    /// hardware colour's own alpha is discarded — a seed is opaque by definition here.</summary>
    private static string ToHexSeed(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>
    /// Swaps the base theme file AND sets <c>RequestedThemeVariant</c> from the preset's own mapping
    /// (Light only for SolarFlare, Dark otherwise). Used only by <see cref="SetBaseTheme"/> and
    /// <see cref="ApplyThemeSync"/>, which have no <c>isLightTheme</c> of their own to set the variant
    /// from — <see cref="ApplyCustomizationCore"/> calls <see cref="SwapBaseThemeDictionary"/> instead
    /// (RemEx-ap3pd) so it remains the ONLY place that assigns the variant on that path.
    /// </summary>
    private void ApplyBaseThemeInternal(AppTheme theme)
    {
        if (Application.Current?.Resources is not ResourceDictionary) return;

        SwapBaseThemeDictionary(theme);

        if (Application.Current is { })
        {
            Application.Current.RequestedThemeVariant = theme == AppTheme.SolarFlare
                ? ThemeVariant.Light
                : ThemeVariant.Dark;
        }
    }

    /// <summary>
    /// Swaps the base theme file merged into <c>Application.Resources</c>, without touching
    /// <c>RequestedThemeVariant</c>. Split out of <see cref="ApplyBaseThemeInternal"/> (RemEx-ap3pd)
    /// so <see cref="ApplyCustomizationCore"/> can replace the dictionary without also flipping the
    /// variant from the preset's own guess — it sets the variant itself afterwards, once, from the
    /// real <c>isLightTheme</c> decision.
    /// </summary>
    private void SwapBaseThemeDictionary(AppTheme theme)
    {
        if (Application.Current?.Resources is not ResourceDictionary resources) return;

        _baseThemeResources = SwapBaseTheme(resources.MergedDictionaries, _baseThemeResources, BaseThemeUri(theme));
    }

    /// <summary>
    /// The single <see cref="ThemeVariant"/> an apply should end on, computed once from the
    /// light/dark decision (RemEx-ap3pd). Pulled out so the "compute once" rule has one place a test
    /// can pin without needing a live <c>Application.Current</c> — this assembly has no
    /// <c>Avalonia.Headless</c> reference, so <see cref="ApplyCustomizationCore"/>'s own assignment
    /// never runs under test (see <c>ThemeSwapMergedDictionaryTests</c>).
    /// </summary>
    internal static ThemeVariant ResolveThemeVariant(bool isLightTheme) =>
        isLightTheme ? ThemeVariant.Light : ThemeVariant.Dark;

    /// <summary>The folder every selectable base theme file lives in.</summary>
    private const string ThemeDictionaryPrefix = "avares://Remex.Desktop/Themes/";

    /// <summary>The theme file a preset resolves to. <c>Dynamic</c> has no file of its own and
    /// paints from the seed, so it rides on BaseDarkGlass's geometry.</summary>
    internal static Uri BaseThemeUri(AppTheme theme) =>
        new($"{ThemeDictionaryPrefix}{(theme == AppTheme.Dynamic ? "BaseDarkGlass" : theme.ToString())}.axaml");

    /// <summary>
    /// The base theme files, by source string — the ONLY dictionaries a theme switch is allowed to
    /// remove. Four entries for five presets, because <see cref="AppTheme.Dynamic"/> rides on
    /// BaseDarkGlass. Ordinal on purpose: these paths are written by this file and by
    /// <c>App.axaml</c>, and an avares URI that differed by case would not have resolved at all.
    /// </summary>
    private static readonly HashSet<string> BaseThemeSources =
        Enum.GetValues<AppTheme>()
            .Select(theme => BaseThemeUri(theme).OriginalString)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Replaces the base theme merged into <paramref name="dictionaries"/> with the one at
    /// <paramref name="uri"/>, and returns the include that was inserted so the caller can hand it
    /// back as <paramref name="current"/> next time.
    /// </summary>
    /// <remarks>
    /// REMOVES BASE THEMES ONLY, NOT EVERY DICTIONARY (RemEx-gcqw5). This used to clear everything
    /// that was not the override dictionary, which did replace the previous theme but also deleted
    /// any other <c>ResourceInclude</c> <c>App.axaml</c> merges — on the FIRST theme switch, never
    /// at startup, with no exception and no log line. RemEx-qbzl1 had to move the Card
    /// <c>ControlTheme</c> out of a merged dictionary to escape it; the next one added would have
    /// been caught the same way.
    ///
    /// MATCHED AGAINST <see cref="BaseThemeSources"/> — the exact four files, NOT the
    /// <c>Themes/</c> folder prefix. That folder also holds <c>Chrome/WindowChrome.axaml</c>
    /// (merged by <c>MainWindow.axaml</c>) and <c>Shared/FallbackPalette.axaml</c>. A prefix test
    /// would eat either of those the moment it was hoisted to app scope AND leave the real theme
    /// sitting behind the new one, where it keeps painting — the same silent failure this method
    /// exists to remove, in a narrower disguise.
    ///
    /// <paramref name="current"/> is null on the first call, because the theme in place then is the
    /// one <c>App.axaml</c> declared rather than one this service inserted. It still has to go, or
    /// it would outrank every later theme: the override dictionary is appended LAST to take
    /// precedence, so position in this list is priority, and a stale theme left behind the new one
    /// at index 0 would keep painting.
    ///
    /// EVERY match goes, not just the first. A duplicate base theme is precisely the state that
    /// paints the wrong palette forever, so sweeping the whole list is what keeps this self-healing
    /// the way the clear-everything loop it replaced was.
    ///
    /// Insert at 0 rather than append, for that same reason: the theme is the floor everything else
    /// overrides.
    ///
    /// WORTH KNOWING BEFORE YOU EXTEND THIS (RemEx-bnz2x, 2026-09-09): the four preset dictionaries
    /// this swaps between are now byte-for-byte equivalent — merge-only stubs. Every key that used
    /// to differ per preset was either already overwritten from settings on each apply, or moved to
    /// <c>Themes/Shared/FallbackPalette.axaml</c> when <c>CardBorderThickness</c> became a setting.
    /// So the swap is currently a no-op in effect, and this whole <c>AppTheme</c>/<c>BaseThemeUri</c>
    /// mechanism is a candidate for retirement. It was left in place deliberately rather than ripped
    /// out in that bead: the stubs are what those two still key off, and collapsing the mechanism is
    /// a bigger change than the one that made it redundant. Do not add per-preset keys back here to
    /// give it something to do — the reason they left is that ThemeService overwrote them anyway.
    /// </remarks>
    internal static IResourceProvider SwapBaseTheme(
        IList<IResourceProvider> dictionaries,
        IResourceProvider? current,
        Uri uri)
    {
        // Perf audit P2-1: every apply used to remove-and-reinsert the base theme even when the
        // resolved URI hadn't changed (the same preset re-applied, or a settings change that
        // doesn't touch AppTheme at all - a slider tick still routes through here). That churns a
        // ResourceInclude for no reason - per the remark above, the four preset files are currently
        // byte-for-byte equivalent stubs, so the overwhelming common case swaps in an identical
        // dictionary. Comparing against `current`'s OWN Source - not `uri` in isolation - matters:
        // `current` is null on the very first call (App.axaml's own base theme, not one this service
        // inserted), so that call still swaps. `dictionaries.Contains(current)` guards the skip
        // itself: if `current` were ever dropped from the list by something other than this method,
        // or a duplicate base theme appeared, a same-URI apply must still run the sweep below rather
        // than leave that state in place for good - the self-healing property the sweep exists for.
        if (current is ResourceInclude { Source: { } currentSource } && currentSource == uri
            && dictionaries.Contains(current))
        {
            return current;
        }

        for (var i = dictionaries.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(dictionaries[i], current) || IsBaseTheme(dictionaries[i]))
            {
                dictionaries.RemoveAt(i);
            }
        }

        var include = new ResourceInclude(uri) { Source = uri };
        dictionaries.Insert(0, include);
        return include;
    }

    /// <summary>Whether a merged dictionary is one of the base theme files — that is, something a
    /// theme switch owns and may replace. Anything else merged into <c>Application.Resources</c>
    /// is never a candidate.</summary>
    private static bool IsBaseTheme(IResourceProvider dictionary) =>
        dictionary is ResourceInclude { Source: { } source }
        && BaseThemeSources.Contains(source.OriginalString);

    public void SetResourceOverrideInternal(string key, object value)
    {
        _overrideResources[key] = value;
    }

    /// <summary>
    /// Writes <paramref name="value"/> to <paramref name="resources"/>'s OWN key only when it
    /// differs from what's already there, skipping the write (and the <c>ResourcesChanged</c> it
    /// would fire) otherwise. Perf audit P2-14: own keys (font family/UiScale) can't be batched
    /// into <see cref="_overrideResources"/> the way the ~56 palette resources above are — see the
    /// remark at <see cref="ApplyCustomizationCore"/>'s font-writing block for why a dictionary's
    /// own keys have to be set directly — so this is the next-best thing: don't fire at all when
    /// the apply didn't actually change this particular value. Takes the dictionary itself (not
    /// <c>Application</c>) so it can be exercised directly against a plain <see cref="ResourceDictionary"/>
    /// in a test — <c>ApplyCustomizationCore</c>'s own font-writing block never runs under test at
    /// all, since it's guarded on <c>Application.Current</c>, which is null with no Avalonia.Headless
    /// reference in this assembly.
    /// </summary>
    internal static void SetOwnResourceIfChanged(IResourceDictionary resources, string key, object value)
    {
        if (resources.TryGetValue(key, out var existing) && Equals(existing, value))
        {
            return;
        }

        resources[key] = value;
    }

    private static Color ToColor(uint argb) => Color.FromUInt32(argb);

    /// <summary>Same colour, a different alpha (spec B §2's per-component alphas over a shared role colour).</summary>
    private static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    /// <summary>
    /// Injects a colour from physical hardware (RGB peripherals, via a hardware-sync source) as the
    /// palette SEED — not a single overwritten brush. Runs through the same
    /// generate-and-apply path as any other palette change, so all ~56 derived resources move
    /// together and the change crossfades exactly like a manual seed change does (RemEx-w6c4s).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The user's own seed (<see cref="_userSettings"/>) is untouched by this — it is what
    /// <see cref="ClearHardwareAccent"/> restores. If nothing has been applied yet (no profile
    /// loaded, no <see cref="ApplyCustomization"/> call), there is nothing to layer the colour
    /// onto and this is a no-op beyond recording the override for whenever there is.
    /// </para>
    /// <para>
    /// CALLABLE FROM ANY THREAD. This is driven by a polling loop, so the whole body runs inside
    /// the post rather than reading and writing <see cref="_hardwareAccentOverride"/> on whatever
    /// thread the poller happens to be on. Doing the check-then-act off the dispatcher was a real
    /// hazard, not a theoretical one (review MEDIUM): a poll-thread apply interleaving with a
    /// UI-thread <see cref="ClearHardwareAccent"/> could land its repaint after the clear and leave
    /// the override field null while the hardware colour was still painted — after which every
    /// subsequent clear short-circuits and the palette can never be restored, silently.
    /// </para>
    /// </remarks>
    public void ApplyHardwareAccent(Color color) => PostToUiThread(() =>
    {
        // DEDUPE, mirroring ClearHardwareAccent's own guard and for the same stated reason. The
        // poll reports the same colour every tick for a rig sitting on a static profile; without
        // this, each tick regenerates the palette, swaps all ~56 resources, and restarts
        // RemEx-zgtn1's crossfade — a UI that pulses every 5 seconds forever to show no change.
        // Color is a struct with value equality, so this compares the colour, not a reference.
        if (_hardwareAccentOverride == color) return;

        _hardwareAccentOverride = color;
        if (_userSettings is not { } baseline) return;
        ApplyCustomizationCore(WithHardwareAccentOverride(baseline));
    });

    /// <summary>
    /// Clears a hardware accent override and restores the user's own seed. Called when hardware
    /// sync turns off or the override otherwise needs to end (hardware disconnected, polling
    /// stopped).
    /// </summary>
    /// <remarks>
    /// <para>
    /// No caller drives <see cref="ApplyHardwareAccent"/> / <see cref="ClearHardwareAccent"/> today
    /// — the toggle and its polling service (<c>HardwareThemeService</c>) were removed in RemEx-dbjfy
    /// because the poll body was an empty stub that never contacted real hardware. This injection
    /// path itself stays real (RemEx-w6c4s) for a future source (OpenRGB / L-Connect, tracked in a
    /// follow-up bead) to call into.
    /// </para>
    /// <para>
    /// A no-op when no override is active — disabling sync twice, or disabling it when it was
    /// never really injecting anything, must not re-apply the palette and crossfade for nothing.
    /// Callable from any thread, for the same reason and in the same shape as
    /// <see cref="ApplyHardwareAccent"/>: the check-then-act on the override field happens inside
    /// the post, so the two cannot interleave across threads.
    /// </para>
    /// </remarks>
    public void ClearHardwareAccent() => PostToUiThread(() =>
    {
        if (_hardwareAccentOverride is null) return;
        _hardwareAccentOverride = null;
        if (_userSettings is not { } baseline) return;
        ApplyCustomizationCore(baseline);
    });

    // ─── Test seams (RemEx-w6c4s) — internal, visible to Remex.Desktop.Tests via InternalsVisibleTo.
    // The injection path is meant to be verifiable without hardware; these exist for exactly that
    // and production code has no reason to call them.


    /// <summary>The live hardware override colour, or null when sync is off / has reported nothing.</summary>
    internal Color? HardwareAccentOverride => _hardwareAccentOverride;

    /// <summary>Reads back a key from the override dictionary <see cref="ApplyCustomizationCore"/>
    /// writes to, for asserting what an apply actually produced.</summary>
    internal object? GetOverrideResource(string key) => _overrideResources.TryGetValue(key, out var value) ? value : null;
}
