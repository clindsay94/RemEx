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
/// Ratchets for three consistency sweeps (RemEx-a17sh.3): one monospace resource, one keycap style
/// spelled one way, and corner-radius literals moved onto the geometry tokens.
/// </summary>
/// <remarks>
/// Source scans, the same as <see cref="TypographyVocabularyTests"/>: there is no headless render
/// here, so these prove the markup stays on the shared vocabulary, not that a screen looks right.
/// </remarks>
public class VisualVocabularyRatchetTests
{
    /// <summary>
    /// Literal <c>CornerRadius</c> values (attributes plus style setters) across <c>remex.desktop</c>
    /// after the RemEx-a17sh.3 sweep: 136 -> 69, then 63 when RemEx-a17sh.2 put Home's lopsided cards
    /// on CardCornerRadius, then 62 when About's brand mark moved onto CornerRadiusLarge. What is left is deliberate geometry — circles and
    /// pills sized to their element, per-corner shapes, tracks and values of 4 or less, nested plates
    /// and flyout surfaces at 12, and inline values a comment already calls deliberate. LOWER THIS
    /// when a sweep moves more onto tokens. Never raise it without a reason in the same commit.
    /// </summary>
    private const int CornerRadiusLiteralBaseline = 62;

    private const int RatchetSlack = 10;

    private static readonly Regex MonospaceFace =
        new(@"mono|consolas|menlo|cascadia|courier|lucida console", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex FontFamilyLiteral = new(
        @"(?:\bFontFamily=""|Property=""FontFamily""\s+Value="")(?<v>[^""{][^""]*)""", RegexOptions.Compiled);

    private static readonly Regex CornerRadiusLiteral = new(
        @"(?:\bCornerRadius=""|Property=""CornerRadius""\s+Value="")(?<v>[^""{][^""]*)""", RegexOptions.Compiled);

    private static readonly Regex KeyChordText = new(
        @"<TextBlock\b[^>]*\bText=""(?<v>(?:Ctrl|Alt|Shift|Win)\s*\+[^""]*|Esc)""[^>]*>", RegexOptions.Compiled);

    [Fact]
    public void MonospaceText_UsesTheJetBrainsMonoResource()
    {
        var files = ViewAndControlMarkup().ToList();
        files.Should().NotBeEmpty("the scan must find the Views and Controls markup");
        files.Sum(f => Regex.Matches(f.Text, @"\{StaticResource JetBrainsMono\}").Count)
            .Should().BeGreaterThan(20, "the monospace resource is in wide use; finding almost none means the scan broke");

        var literals = files
            .SelectMany(f => FontFamilyLiteral.Matches(f.Text)
                .Where(m => MonospaceFace.IsMatch(m.Groups["v"].Value))
                .Select(m => $"{f.Name}: FontFamily=\"{m.Groups["v"].Value}\""))
            .ToList();

        literals.Should().BeEmpty(
            "monospace text goes through FontFamily=\"{StaticResource JetBrainsMono}\" (App.axaml), so one " +
            "fallback chain covers Windows and Linux instead of five hand-written spellings");
    }

    [Fact]
    public void Keycaps_UseTheKbdStyle_AndOneSpelling()
    {
        var app = File.ReadAllText(Path.Combine(Desktop(), "App.axaml"));
        app.Should().Contain(@"<Style Selector=""Border.kbd"">", "the shared keycap style lives in App.axaml");

        var sites = new List<string>();
        var problems = new List<string>();
        foreach (var file in AllMarkup())
        {
            foreach (Match m in KeyChordText.Matches(file.Text))
            {
                var key = m.Groups["v"].Value;
                sites.Add($"{file.Name}: {key}");

                if (Regex.IsMatch(key, @"\s"))
                {
                    problems.Add($"{file.Name}: \"{key}\" — write keys as Ctrl+K, no spaces around +");
                }

                var before = file.Text[..m.Index].TrimEnd();
                var opener = Regex.Match(before, @"<[^<>]*>$");
                if (!opener.Success || !Regex.IsMatch(opener.Value, @"^<Border\b[^>]*\bClasses=""kbd"""))
                {
                    problems.Add($"{file.Name}: \"{key}\" is not wrapped in <Border Classes=\"kbd\">");
                }

                if (Regex.IsMatch(m.Value, @"\b(?:FontFamily|FontWeight|Foreground|Background)="""))
                {
                    problems.Add($"{file.Name}: \"{key}\" restyles its own keycap; Border.kbd owns that look");
                }
            }
        }

        sites.Count.Should().BeGreaterThanOrEqualTo(20, "the About flyout, Home and the drawer carry 20 keycaps; " +
            "finding fewer means the scan broke");
        problems.Should().BeEmpty("every keycap is one Border.kbd, spelled Ctrl+K");
    }

    [Fact]
    public void CornerRadiusLiterals_DoNotGrow_AndCardsFollowTheCardToken()
    {
        var files = AllMarkup().ToList();
        files.Count.Should().BeGreaterThan(40, "remex.desktop has ~50 .axaml files; far fewer means the scan broke");
        files.Sum(f => Regex.Matches(f.Text, @"CornerRadius(?:=""|""\s+Value="")\{DynamicResource ").Count)
            .Should().BeGreaterThan(40, "the radius tokens are in wide use; finding almost none means the scan broke");

        var count = files.Sum(f => CornerRadiusLiteral.Matches(f.Text).Count);

        count.Should().BeLessThanOrEqualTo(CornerRadiusLiteralBaseline,
            $"there are {CornerRadiusLiteralBaseline} literal corner radii left and the number may only go down. " +
            "Use {DynamicResource CornerRadiusExtraSmall|Small|Medium|Large|ExtraLarge} (Themes/Shared/" +
            "FallbackPalette.axaml), or CardCornerRadius for a card surface. A genuine one-off (a circle sized " +
            "to its element, a per-corner shape) raises this baseline in the same commit, with the reason");
        count.Should().BeGreaterThan(CornerRadiusLiteralBaseline - RatchetSlack,
            $"the count has dropped well below the pinned baseline of {CornerRadiusLiteralBaseline}; re-pin " +
            "CornerRadiusLiteralBaseline to the new count so the ratchet keeps biting");

        // A card that hard-codes its radius ignores the Personalize corner slider (ThemeService writes
        // CardCornerRadius from settings). Flush chrome (0), per-corner shapes and the stats-strip pill stay.
        var cards = files
            .SelectMany(f => Regex.Matches(f.Text, @"<(?:material:Card|Button\b[^>]*\bClasses=""[^""]*\bcard\b)[^>]*>")
                .Select(m => (f.Name, Tag: m.Value)))
            .ToList();
        cards.Should().NotBeEmpty("the scan must find the card surfaces");

        cards
            .Select(c => (c.Name, Value: CornerRadiusLiteral.Match(c.Tag) is { Success: true } lit ? lit.Groups["v"].Value : null))
            .Where(c => c.Value is not null && c.Value != "0" && !c.Value.Contains(',')
                        && !(c.Name == "HomeView.axaml" && c.Value == "18"))
            .Select(c => $"{c.Name}: CornerRadius=\"{c.Value}\"")
            .Should().BeEmpty("a card surface takes its radius from CardCornerRadius via its style or ControlTheme");
    }

    private static IEnumerable<(string Name, string Text)> ViewAndControlMarkup()
        => new[] { "Views", "Controls" }
            .SelectMany(dir => Directory.EnumerateFiles(Path.Combine(Desktop(), dir), "*.axaml", SearchOption.AllDirectories))
            .Select(f => (Path.GetFileName(f), File.ReadAllText(f)));

    private static IEnumerable<(string Name, string Text)> AllMarkup()
        => Directory.EnumerateFiles(Desktop(), "*.axaml", SearchOption.AllDirectories)
            .Select(f => (Path.GetFileName(f), File.ReadAllText(f)));

    private static string Desktop([CallerFilePath] string thisSourceFile = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisSourceFile)!, "..", "..", "remex.desktop"));
}
