using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Remex.Desktop.Tests.Views;

/// <summary>
/// The spacing scale (RemEx-a17sh.4): every <c>Spacing</c>, <c>RowSpacing</c>, <c>ColumnSpacing</c>,
/// <c>Margin</c> and <c>Padding</c> literal in <c>remex.desktop</c> markup (outside <c>Themes/</c>)
/// sits on 0, 4, 8, 12, 16, 24, 32 or 48, and a uniform value goes through the <c>Spacing*</c> /
/// <c>Thickness*</c> tokens in <c>Themes/Shared/FallbackPalette.axaml</c>.
/// </summary>
/// <remarks>
/// A source scan, like <see cref="VisualVocabularyRatchetTests"/>. What stays off the scale is listed
/// by class in <c>docs/UI-POLISH-LEDGER.md</c>, "Deliberate spacing": hairline and optical nudges,
/// negative alignment margins, template metrics mirrored from Material/Fluent, positional offsets
/// beyond the scale, and values a source comment already calls deliberate.
/// </remarks>
public class SpacingScaleRatchetTests
{
    /// <summary>
    /// Off-scale spacing literals left. LOWER THIS when a sweep moves more onto the scale. Never raise
    /// it without a reason in the same commit.
    /// </summary>
    private const int OffScaleLiteralBaseline = 264;

    /// <summary>
    /// Uniform, non-zero, on-scale literals (<c>Spacing="8"</c>, <c>Padding="16"</c>) that should be a
    /// token. LOWER THIS as views migrate.
    /// </summary>
    private const int UniformLiteralBaseline = 214;

    private const int RatchetSlack = 10;

    internal static readonly double[] Scale = { 0, 4, 8, 12, 16, 24, 32, 48 };

    private const string Props = "(?:Spacing|RowSpacing|ColumnSpacing|Margin|Padding)";

    private static readonly Regex AttributeLiteral = new(
        @"(?<![\w.:])(?<p>" + Props + @")=""(?<v>[^""{][^""]*)""", RegexOptions.Compiled);

    private static readonly Regex SetterLiteral = new(
        @"Property=""(?<p>" + Props + @")""\s+Value=""(?<v>[^""{][^""]*)""", RegexOptions.Compiled);

    private static readonly Regex Comment = new(@"<!--.*?-->", RegexOptions.Singleline | RegexOptions.Compiled);

    [Fact]
    public void OffScaleSpacingLiterals_DoNotGrow()
    {
        var literals = Literals().ToList();
        literals.Count.Should().BeGreaterThan(500,
            "remex.desktop carries ~1000 spacing values; far fewer means the scan broke");

        var offScale = literals.Where(l => !OnScale(l.Value)).ToList();

        offScale.Count.Should().BeLessThanOrEqualTo(OffScaleLiteralBaseline,
            $"there are {OffScaleLiteralBaseline} off-scale spacing literals left and the number may only go down. " +
            "Put every component on 0/4/8/12/16/24/32/48, and a uniform value on {DynamicResource SpacingN} or " +
            "{DynamicResource ThicknessN} (PageMargin for a page's outer margin). A genuine exception raises this " +
            "baseline in the same commit, with its class added to the ledger's \"Deliberate spacing\". New: " +
            string.Join("; ", offScale.Take(15).Select(l => l.ToString())));
        offScale.Count.Should().BeGreaterThan(OffScaleLiteralBaseline - RatchetSlack,
            $"the count has dropped well below the pinned baseline of {OffScaleLiteralBaseline}; re-pin " +
            "OffScaleLiteralBaseline to the new count so the ratchet keeps biting");
    }

    [Fact]
    public void UniformOnScaleLiterals_UseTheTokens()
    {
        var uniform = Literals()
            .Where(l => OnScale(l.Value) && Components(l.Value) is var c && c.Length > 0 && c[0] != 0 && c.All(x => x == c[0]))
            .ToList();

        uniform.Count.Should().BeLessThanOrEqualTo(UniformLiteralBaseline,
            "a uniform spacing value goes through {DynamicResource SpacingN} (Spacing, RowSpacing, ColumnSpacing) " +
            "or {DynamicResource ThicknessN} (Margin, Padding). New: " +
            string.Join("; ", uniform.Take(15).Select(l => l.ToString())));
        uniform.Count.Should().BeGreaterThan(UniformLiteralBaseline - RatchetSlack,
            $"the count has dropped well below the pinned baseline of {UniformLiteralBaseline}; re-pin " +
            "UniformLiteralBaseline to the new count so the ratchet keeps biting");
    }

    [Fact]
    public void TheScaleTokens_AreDeclaredOnce_WithTheirOwnValues()
    {
        var palette = File.ReadAllText(Path.Combine(Desktop(), "Themes", "Shared", "FallbackPalette.axaml"));

        foreach (var step in Scale.Where(s => s > 0))
        {
            var n = step.ToString(CultureInfo.InvariantCulture);
            palette.Should().MatchRegex($@"<x:Double x:Key=""Spacing{n}"">{n}</x:Double>",
                $"Spacing{n} is the x:Double for Spacing and Grid gaps");
            palette.Should().MatchRegex($@"<Thickness x:Key=""Thickness{n}"">{n}</Thickness>",
                $"Thickness{n} is the uniform Thickness for Margin and Padding");
        }

        palette.Should().MatchRegex(@"<Thickness x:Key=""PageMargin"">32</Thickness>",
            "every page shares one outer margin (L-038)");
    }

    [Fact]
    public void TheScan_CanTellOnScaleFromOffScale()
    {
        OnScale("0,0,8,0").Should().BeTrue();
        OnScale("16 8").Should().BeTrue();
        OnScale("20").Should().BeFalse("20 is off the scale");
        OnScale("12,18").Should().BeFalse();
        OnScale("-8,0,0,0").Should().BeFalse("a negative alignment margin is counted as an exception");
        OnScale("Auto").Should().BeFalse();

        Literals().Should().Contain(l => !OnScale(l.Value), "the markup still carries counted exceptions");
    }

    private static bool OnScale(string value)
    {
        var c = Components(value);
        return c.Length > 0 && c.All(x => Scale.Contains(x));
    }

    private static double[] Components(string value)
    {
        var parts = Regex.Split(value.Trim(), @"[,\s]+").Where(p => p.Length > 0).ToArray();
        var result = new double[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out result[i]))
            {
                return Array.Empty<double>();
            }
        }

        return result;
    }

    private sealed record Literal(string File, string Property, string Value)
    {
        public override string ToString() => $"{File}: {Property}=\"{Value}\"";
    }

    private static IEnumerable<Literal> Literals()
    {
        var root = Desktop();
        var themes = Path.Combine(root, "Themes") + Path.DirectorySeparatorChar;
        foreach (var path in Directory.EnumerateFiles(root, "*.axaml", SearchOption.AllDirectories))
        {
            if (path.StartsWith(themes, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var text = Comment.Replace(File.ReadAllText(path), " ");
            var name = Path.GetRelativePath(root, path);
            foreach (var rx in new[] { AttributeLiteral, SetterLiteral })
            {
                foreach (Match m in rx.Matches(text))
                {
                    yield return new Literal(name, m.Groups["p"].Value, m.Groups["v"].Value);
                }
            }
        }
    }

    private static string Desktop([CallerFilePath] string thisSourceFile = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisSourceFile)!, "..", "..", "remex.desktop"));
}
