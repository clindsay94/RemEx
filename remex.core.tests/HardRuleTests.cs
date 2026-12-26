using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Remex.Core.Tests;

/// <summary>Hard rules from <c>.claude/CLAUDE.md</c> that a source scan can check (RemEx-ch9ax).</summary>
public class HardRuleTests
{
    // Lower a number when a call goes away. Never raise one: use GetRequiredService<T>().
    private static readonly Dictionary<string, int> GetServiceBaseline = new(StringComparer.Ordinal)
    {
        ["remex.agent/HostBootstrapper.cs"] = 3,
        ["remex.desktop/App.axaml.cs"] = 3,
        ["remex.desktop/MainWindow.axaml.cs"] = 5,
        ["remex.desktop/ViewModels/ConnectionViewModel.cs"] = 3,
        ["remex.desktop/ViewModels/ShellViewModel.cs"] = 6,
        ["remex.desktop/Views/CanvasView.axaml.cs"] = 1,
        ["remex.desktop/Views/SettingsView.axaml.cs"] = 2,
    };

    private static string RepoRoot([CallerFilePath] string thisSourceFile = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisSourceFile)!, ".."));

    [Fact]
    public void NoNewOptionalServiceLookups()
    {
        var root = RepoRoot();
        var counts = new[] { "remex.agent", "remex.core", "remex.desktop" }
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(root, p), "*.cs", SearchOption.AllDirectories))
            .Select(f => (Name: Path.GetRelativePath(root, f).Replace('\\', '/'), Text: File.ReadAllText(f)))
            .Where(f => !f.Name.Contains("/obj/", StringComparison.Ordinal) && !f.Name.Contains("/bin/", StringComparison.Ordinal))
            .Select(f => (f.Name, Count: Regex.Count(f.Text, @"\.GetService<")))
            .Where(f => f.Count > 0)
            .ToList();

        Assert.NotEmpty(counts);
        var over = counts.Where(f => f.Count > GetServiceBaseline.GetValueOrDefault(f.Name)).ToList();
        Assert.True(
            over.Count == 0,
            "Use GetRequiredService<T>(), never GetService<T>(). New calls in: "
            + string.Join(", ", over.Select(f => $"{f.Name} ({f.Count})")));
    }

    [Fact]
    public void ThemePresetsHoldNoHexColours()
    {
        var presets = Directory.GetFiles(Path.Combine(RepoRoot(), "remex.desktop", "Themes"), "*.axaml");
        Assert.NotEmpty(presets);

        foreach (var preset in presets)
        {
            var markup = Regex.Replace(File.ReadAllText(preset), "<!--.*?-->", "", RegexOptions.Singleline);
            var hex = Regex.Match(markup, "#[0-9A-Fa-f]{3,8}\\b");
            Assert.False(
                hex.Success,
                $"{Path.GetFileName(preset)} contains {hex.Value}. A new colour goes in "
                + "Themes/Shared/FallbackPalette.axaml and ThemeService.ApplyCustomization.");
        }
    }

    [Fact]
    public void AutostartStaysElevatedAndInteractive()
    {
        // A medium-integrity start can't read cert.pfx, which breaks every pinned pairing.
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "autostart-remex.ps1"));
        Assert.Matches(@"New-ScheduledTaskPrincipal[^\r\n]*-LogonType Interactive[^\r\n]*-RunLevel Highest", script);
    }
}
