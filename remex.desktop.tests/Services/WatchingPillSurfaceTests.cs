using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace Remex.Desktop.Tests.Services;

/// <summary>
/// Source-level guards for the watching pill and the tray tooltip (RemEx-vvzv5). The pill appears over
/// whatever the user is doing, often a full-screen game, so a single <c>Activate()</c> or a reference to
/// the main window would steal the foreground or tie the pill to a window a <c>--minimized</c> start
/// never builds. Neither shows up in a headless test, so the markup and code are read instead.
/// </summary>
public class WatchingPillSurfaceTests
{
    private static readonly string[] PillCodeFiles =
    [
        Path.Combine("remex.desktop", "Views", "WatchingPillWindow.axaml.cs"),
        Path.Combine("remex.desktop", "Views", "WatchingBorderWindow.axaml.cs"),
        Path.Combine("remex.desktop", "Controls", "WatchingBorder", "WatchingBorderControl.cs"),
        Path.Combine("remex.desktop", "Services", "WatchingPillPresenter.cs"),
    ];

    [Fact]
    public void ThePillWindowAndPresenterNeverActivateFocusOrReachForTheMainWindow()
    {
        var banned = new (string Name, Regex Pattern)[]
        {
            ("MainWindow", new Regex(@"\bMainWindow\b")),
            ("ShowDialog", new Regex(@"\bShowDialog\b")),
            // Bare too: inside the Window subclass an Activate() needs no receiver.
            ("Activate(", new Regex(@"\bActivate\s*\(")),
            ("Focus(", new Regex(@"\bFocus\s*\(")),
        };

        foreach (var relative in PillCodeFiles)
        {
            var code = StripCSharpComments(Read(relative));
            code.Should().NotBeEmpty($"{relative} must exist and be scanned, or this guard proves nothing");
            code.Should().Contain("class Watching", $"{relative} is not the file this guard means to scan");

            foreach (var (name, pattern) in banned)
            {
                pattern.IsMatch(code).Should().BeFalse(
                    $"{relative} must not use {name}: the pill is ownerless and never takes the foreground");
            }
        }
    }

    [Fact]
    public void ThePillWindowMarkupCarriesTheNoFocusProperties()
    {
        var xaml = Regex.Replace(Read(Path.Combine("remex.desktop", "Views", "WatchingPillWindow.axaml")),
            "<!--.*?-->", string.Empty, RegexOptions.Singleline);
        var root = Regex.Match(xaml, @"<Window\b[^>]*>", RegexOptions.Singleline);
        root.Success.Should().BeTrue("the pill markup must have a <Window> root to scan");
        root.Value.Should().Contain("WatchingPillWindow", "this is not the pill's root element");

        root.Value.Should().Contain(@"Topmost=""True""");
        root.Value.Should().Contain(@"ShowActivated=""False""", "showing the pill must not take the foreground");
        root.Value.Should().Contain(@"Focusable=""False""");
        root.Value.Should().Contain(@"ShowInTaskbar=""False""", "the pill is not an app window");

        var stop = Regex.Match(xaml, @"<Button\b[^>]*x:Name=""StopButton""[^>]*>", RegexOptions.Singleline);
        stop.Success.Should().BeTrue("the pill must have a Stop button to scan");
        stop.Value.Should().Contain(@"Focusable=""False""", "clicking Stop must not focus the pill");
        stop.Value.Should().Contain("AutomationProperties.Name");
    }

    [Fact]
    public void TheBorderMarkupCarriesTheNoFocusPropertiesAndNoColours()
    {
        var xaml = Regex.Replace(Read(Path.Combine("remex.desktop", "Views", "WatchingBorderWindow.axaml")),
            "<!--.*?-->", string.Empty, RegexOptions.Singleline);
        var root = Regex.Match(xaml, @"<Window\b[^>]*>", RegexOptions.Singleline);
        root.Success.Should().BeTrue("the border markup must have a <Window> root to scan");
        root.Value.Should().Contain("WatchingBorderWindow", "this is not the border's root element");

        root.Value.Should().Contain(@"Topmost=""True""");
        root.Value.Should().Contain(@"ShowActivated=""False""", "showing the border must not take the foreground");
        root.Value.Should().Contain(@"Focusable=""False""");
        root.Value.Should().Contain(@"ShowInTaskbar=""False""");
        root.Value.Should().Contain(@"IsHitTestVisible=""False""", "the border covers the screen and must never take a click, even before the Win32 styles land");
        root.Value.Should().Contain(@"Background=""Transparent""");

        Regex.IsMatch(xaml, "#[0-9A-Fa-f]{3,8}\\b").Should().BeFalse("colours come from the role brushes, never a hex literal");
    }

    [Fact]
    public void TheBorderTakesItsColoursFromTheLiveRoleBrushes()
    {
        var code = StripCSharpComments(Read(Path.Combine("remex.desktop", "Views", "WatchingBorderWindow.axaml.cs")));
        code.Should().Contain("class WatchingBorderWindow", "this is not the border's code-behind");

        var keys = Regex.Matches(code, @"BrushColour\(""(\w+)""\)").Select(m => m.Groups[1].Value).ToList();
        keys.Should().NotBeEmpty("a scan that finds no brush lookup proves nothing");
        keys.Should().Equal("AccentPrimaryBrush", "PaletteSecondaryBrush", "PaletteTertiaryBrush");
    }

    [Fact]
    public void TheBorderWindowIsMadeClickThroughOnceItHasAWindow()
    {
        var code = StripCSharpComments(Read(Path.Combine("remex.desktop", "Views", "WatchingBorderWindow.axaml.cs")));
        code.Should().Contain("class WatchingBorderWindow", "this is not the border's code-behind");
        code.Should().Contain("WatchingPillWin32.ApplyBorder(",
            "without ApplyBorder the border takes every click on the screen");
        code.Should().NotContain("WatchingPillWin32.Apply(", "the pill's Apply leaves the border clickable");
    }

    [Fact]
    public void EveryTrayTooltipWriteGoesThroughWithViewing()
    {
        var code = StripCSharpComments(Read(Path.Combine("remex.desktop", "App.axaml.cs")));
        var assignments = Regex.Matches(code, @"\.ToolTipText\s*=(?!=)([^;]*);");

        assignments.Should().NotBeEmpty("App.axaml.cs writes the tray tooltip; a scan that finds no write is blind");
        foreach (Match assignment in assignments)
        {
            assignment.Groups[1].Value.Should().Contain("TrayTooltip.WithViewing(",
                "a tooltip written around WithViewing drops or buries the 'is viewing this screen' line");
        }
    }

    private static string StripCSharpComments(string code)
    {
        var withoutBlocks = Regex.Replace(code, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(withoutBlocks, @"//.*$", string.Empty, RegexOptions.Multiline);
    }

    private static string Read(string relative) => File.ReadAllText(Path.Combine(RepoRoot(), relative));

    private static string RepoRoot([CallerFilePath] string thisSourceFile = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisSourceFile)!, "..", ".."));
}
