using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Remex.Desktop.Tests.Views;

/// <summary>
/// Guards the type vocabulary (RemEx-9iz00.2) documented in <c>docs/TYPOGRAPHY-VOCABULARY.md</c>.
/// </summary>
/// <remarks>
/// <para>
/// A RATCHET, NOT A GATE. The sweep this vocabulary exists for happens in the Phase 4 view beads, one
/// screen at a time, because collapsing the 11/12/13 band changes text density on every screen and
/// there is no headless render to check it against (RemEx-0e9eq). So the useful assertion today is
/// not "there are no inline font sizes" — there are 518 of them — it is "there are no MORE than
/// there were". A ratchet cannot be satisfied by adding a number, only by removing one, and it turns
/// every future view bead into a downward step instead of relying on anyone remembering to sweep.
/// </para>
/// <para>
/// The direction matters and is enforced in BOTH directions on purpose: the count going UP fails
/// because that is the regression, and the count going DOWN far enough also fails, telling whoever
/// did the sweep to lower the baseline in this file. Without the second half the baseline rots into
/// a number nobody trusts, which is how a ratchet quietly becomes decoration.
/// </para>
/// <para>
/// Why the survey on the bead said 435 and this says 518: the survey ran 2026-08-27, the vocabulary
/// landed 2026-08-31, and 83 more inline sizes were added in between — by the Phase 2 shell-chrome
/// beads, which is to say by work that was following the rules as they existed. That growth over
/// four days is the whole argument for pinning the number.
/// </para>
/// <para>
/// Source scan, not a rendering test, for the reason the whole suite is
/// (<see cref="ShellSettingsSideSheetTests"/>): there is no headless Avalonia harness here. This
/// cannot prove any screen looks right. It proves the count is not growing.
/// </para>
/// </remarks>
public class TypographyVocabularyTests
{
    /// <summary>
    /// Inline <c>FontSize="N"</c> occurrences across <c>remex.desktop</c>, measured 2026-09-01 after
    /// the RemEx-a6xnd sweep of <c>SettingsView.axaml</c> (63 of its 64 sites moved onto the Theme
    /// type scale; the one TextBox has no matching ControlTheme and stays inline) landed after the
    /// RemEx-enbqf sweep of <c>RemoteView.axaml</c> (27 sites; its SelectableTextBlock stays
    /// inline). 458 (the RemEx-oszfm baseline) minus both sweeps is 368. Re-pinned to 350 on
    /// 2026-09-02 after the RemEx-ep10v sweep of <c>AboutView.axaml</c> (18 sites; its three
    /// SelectableTextBlocks stay inline). Re-pinned to 298 on 2026-09-02 after the RemEx-z7706
    /// sweep of <c>FileTransferView.axaml</c> (44 sites; its two TextBoxes and one
    /// SelectableTextBlock stay inline). LOWER THIS when a Phase 4 view bead sweeps a screen.
    /// Never raise it.
    /// </summary>
    // Re-pinned by RemEx-ygit2 (TaskManagerView sweep): 298 -> 289.
    // Re-pinned by RemEx-o2fee (AppLauncherView sweep): 289 -> 283.
    // Re-pinned by RemEx-evw7y (CanvasView sweep): 283 -> 240 (43 sites; its two TextBoxes stay inline).
    // Re-pinned by RemEx-jttwu (RemoteDesktopView sweep): 240 -> 200 (40 sites; its two ComboBoxes
    // and one TextBox stay inline).
    // Re-pinned by RemEx-r8skw (ConnectionView + PairingQrPanelView + PairingPinPanelView sweep):
    // 200 -> 184 (16 sites; the PIN panel's SelectableTextBlock stays inline).
    // Re-pinned by RemEx-ckuox (SetAlertDialog + SecondMetricDialog + AddProgramWindow sweep):
    // 184 -> 168 (16 sites; SetAlertDialog's NumericUpDown stays inline).
    // Re-pinned by RemEx-133ik (TrayBalloonWindow Material toast restyle): 168 -> 165 (3 sites:
    // GlyphText, TitleText, MessageText moved onto the type-scale ControlThemes).
    // Re-pinned by RemEx-tzl85 (TrayFlyoutWindow Material surface sweep): 165 -> 160 (5 sites).
    // Re-pinned by RemEx-ja246 (CommandPaletteWindow Material sweep): 160 -> 156 (4 sites).
    // Re-pinned by RemEx-2m7fr (ConfirmationDialog + FileConsentDialog + RestorePromptWindow
    // Material sweep): 156 -> 148 (7 sites here, plus the one RemEx-leatt dropped inside the slack).
    // Re-pinned by RemEx-72s7l (ShellView tutorial overlay + splash handoff sweep): 148 -> 74
    // (74 sites: 17 page titles onto Headline5TextBlock, 24 body paragraphs onto Body2TextBlock,
    // 11 note/step captions onto CaptionTextBlock, plus the header Overline and the earlier sweeps'
    // slack finally landing below the ratchet).
    // Re-pinned by RemEx-72s7l (review round 2): 74 -> 73 (the tutorial "don't show again"
    // checkbox label moved off inline FontSize="12" onto CaptionTextBlock).
    // Re-pinned by RemEx-jt6w5.3: 73 -> 63 (3 sites removed here; the other 7 of the slack predate
    // this task).
    // Re-pinned by RemEx-jt6w5.5: 63 -> 64 (one section header matching its five siblings in
    // PersonalizationPanelView).
    // Re-pinned by RemEx-4kv0g.18.6: 64 -> 65 (the new Flyout section's header, matching its six
    // siblings in PersonalizationPanelView - every other new string in that section uses
    // Theme="{StaticResource CaptionTextBlock}" instead of an inline size).
    // Re-pinned by RemEx-a17sh.2: 65 -> 52 (About's two build-id hashes moved onto the caption size;
    // the other 11 had already gone without a re-pin).
    private const int InlineFontSizeBaseline = 52;

    /// <summary>
    /// How far below the baseline the count may drift before the test asks for the baseline to be
    /// re-pinned. Wide enough that one view's sweep does not have to touch this file mid-review,
    /// tight enough that the number cannot go stale by a hundred.
    /// </summary>
    private const int RatchetSlack = 40;

    [Fact]
    public void InlineFontSizes_DoNotGrow()
    {
        var count = InlineFontSizeCount();

        count.Should().BeLessThanOrEqualTo(InlineFontSizeBaseline,
            $"inline FontSize is what the type vocabulary replaces — there are {InlineFontSizeBaseline} " +
            "left and the number may only go down. Use a Material type ControlTheme instead: " +
            "Theme=\"{StaticResource CaptionTextBlock}\" and friends. The mapping from every current " +
            "size is the table in docs/TYPOGRAPHY-VOCABULARY.md. If the new size genuinely is not " +
            "type — artwork, a control theme's own setter — add it to that file's exceptions list " +
            "and raise this baseline in the same commit, with the reason");

        count.Should().BeGreaterThan(InlineFontSizeBaseline - RatchetSlack,
            $"the count has dropped well below the pinned baseline of {InlineFontSizeBaseline}, which " +
            "means a sweep landed without re-pinning it. Set InlineFontSizeBaseline to the new count " +
            "so the ratchet keeps biting — a baseline far above reality stops catching anything");
    }

    [Fact]
    public void TheDeadTypographyClasses_StayDeleted()
    {
        // All three had zero usages when they were removed. .caption additionally collided by NAME
        // with Material.Avalonia's own Resources/Compatibility/TextBlockClasses.axaml, which defines
        // `:is(Control).caption` as well as `:is(Control).Caption`. RemEx does not merge that
        // dictionary today, so there was no live conflict — but re-adding a TextBlock.caption here
        // re-arms it for the day a Phase 4 sweep does merge it, at which point two definitions match
        // the same class and declaration order decides.
        var app = File.ReadAllText(Path.Combine(RepoRoot(), "remex.desktop", "App.axaml"));

        foreach (var dead in new[] { "h1", "h2", "caption" })
        {
            app.Should().NotMatchRegex($@"<Style Selector=""TextBlock\.{dead}""",
                $"TextBlock.{dead} was deleted as unused — see docs/TYPOGRAPHY-VOCABULARY.md. " +
                "Material's type ControlThemes cover this role");
        }
    }

    [Fact]
    public void TheSurvivingClasses_KeepWhatTheThemeCannotSupply()
    {
        // page-title and page-subtitle are NOT retired by this bead precisely because they carry the
        // live font-family binding. CustomizationViewModel's picker reaches text through
        // PageTitleFontFamily (page-subtitle through its OWN key, PageSubtitleFontFamily, since
        // RemEx-n6csl); a Material type ControlTheme sets size and weight only. Anyone "finishing
        // the migration" by swapping these for Headline5TextBlock and deleting the class silently
        // breaks the font picker on this text, and nothing else in this suite would notice.
        var app = File.ReadAllText(Path.Combine(RepoRoot(), "remex.desktop", "App.axaml"));

        foreach (var (cls, expectedFontFamilyKey) in new[]
                 {
                     ("page-title", "PageTitleFontFamily"),
                     ("page-subtitle", "PageSubtitleFontFamily"),
                 })
        {
            var style = Regex.Match(app,
                $@"<Style Selector=""TextBlock\.{cls}"">(?<body>.*?)</Style>",
                RegexOptions.Singleline);

            style.Success.Should().BeTrue($"TextBlock.{cls} is still in use and must still be declared");
            style.Groups["body"].Value.Should().Contain(expectedFontFamilyKey,
                $"{cls} exists to carry the live font-family binding that a Material type " +
                "ControlTheme cannot — dropping it breaks the font picker on this text");
        }
    }

    private static int InlineFontSizeCount()
    {
        var desktop = Path.Combine(RepoRoot(), "remex.desktop");
        var pattern = new Regex(@"FontSize=""\d", RegexOptions.Compiled);

        return Directory
            .EnumerateFiles(desktop, "*.axaml", SearchOption.AllDirectories)
            .Sum(f => pattern.Matches(File.ReadAllText(f)).Count);
    }

    private static string RepoRoot([CallerFilePath] string thisSourceFile = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisSourceFile)!, "..", ".."));
}
