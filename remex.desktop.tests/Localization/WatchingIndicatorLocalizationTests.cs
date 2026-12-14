using System.IO;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Remex.Core.Models;
using Remex.Desktop.Services;

namespace Remex.Desktop.Tests.Localization;

/// <summary>
/// Every string the watching indicator shows exists in all nine languages (RemEx-vvzv5). Pinned
/// directly rather than left to check-localization.ps1, whose baseline can absorb a new miss.
/// </summary>
public class WatchingIndicatorLocalizationTests
{
    // Keys that format a device name or a count.
    private static readonly string[] Formatted = ["Watching_PillSingle", "Watching_PillMultiple"];

    private static readonly string[] Keys =
    [
        "Watching_PillSingle",
        "Watching_PillUnnamed",
        "Watching_PillMultiple",
        DesktopViewing.PeekingKey,
        "Watching_Stop",
        "Watching_StopTooltip",
        "A11y_WatchingPill",
        "A11y_WatchingStop",
        "Tray_Menu_StopViewing",
        "Settings_WatchingIndicatorTrayOnly",
        "Settings_WatchingIndicatorTrayOnlyDesc",
        "Settings_WatchingIndicatorTrayOnlyTooltip",
        "Custom_ViewingBorder",
        "Custom_ViewingBorderDesc",
        "Custom_ViewingBorderAura",
        "Custom_ViewingBorderAuraDesc",
        "Custom_ViewingBorderGlow",
        "Custom_ViewingBorderGlowDesc",
        "Custom_ViewingBorderTrayOnlyTooltip",
        WatchingBorderNotice.TitleKey,
        WatchingBorderNotice.BodyKey,
    ];

    // The notice and the tray-only tooltip send the reader to other controls, so they must name them as shown.
    [Theory]
    [InlineData("Strings.resx")]
    [InlineData("Strings.es.resx")]
    [InlineData("Strings.fr.resx")]
    [InlineData("Strings.hi.resx")]
    [InlineData("Strings.id.resx")]
    [InlineData("Strings.pl.resx")]
    [InlineData("Strings.pt-BR.resx")]
    [InlineData("Strings.tr.resx")]
    [InlineData("Strings.uk.resx")]
    public void TheBorderStringsNameTheControlsTheyPointTo_InTheSameLanguage(string fileName)
    {
        var strings = LoadResx(fileName);
        var body = strings[WatchingBorderNotice.BodyKey];

        Assert.Contains(strings["Personalize_Title"], body);
        Assert.Contains(strings["Custom_Tab_Layout"], body);
        Assert.Contains(strings["Custom_ViewingBorderGlow"], body);
        Assert.Contains(strings["Settings_WatchingIndicatorTrayOnly"], strings["Custom_ViewingBorderTrayOnlyTooltip"]);
    }

    [Fact]
    public void EnglishDeclaresEveryKey_WithThePlaceholdersItsCallersFill()
    {
        var english = LoadResx("Strings.resx");

        foreach (var key in Keys)
        {
            Assert.True(english.ContainsKey(key), $"Strings.resx does not declare {key}");
            Assert.False(string.IsNullOrWhiteSpace(english[key]), $"Strings.resx: {key} is blank");
            Assert.Equal(Formatted.Contains(key), english[key].Contains("{0}"));
        }
    }

    [Fact]
    public void EveryKeyDescribeCanReturn_IsOneOfThePinnedKeys_AndTakesItsArgument()
    {
        var display = new DesktopDisplayInfo { DisplayId = "D1", IsPrimary = true, Width = 1920, Height = 1080 };
        var named = new DesktopViewer("phone-a", "Pixel 9", DesktopCaptureMode.Monitor, [display]);
        var unnamed = new DesktopViewer("phone-b", null, DesktopCaptureMode.Monitor, [display]);
        var english = LoadResx("Strings.resx");

        foreach (var viewers in new[] { new[] { named }, new[] { unnamed }, new[] { named, unnamed } })
        {
            var line = DesktopViewing.Describe(viewers);
            Assert.True(line.HasValue);
            var (key, argument) = line!.Value;

            Assert.Contains(key, Keys);
            Assert.Equal(argument is not null, english[key].Contains("{0}"));
        }
    }

    [Theory]
    [InlineData("Strings.es.resx")]
    [InlineData("Strings.fr.resx")]
    [InlineData("Strings.hi.resx")]
    [InlineData("Strings.id.resx")]
    [InlineData("Strings.pl.resx")]
    [InlineData("Strings.pt-BR.resx")]
    [InlineData("Strings.tr.resx")]
    [InlineData("Strings.uk.resx")]
    public void EveryLocaleCarriesEveryKey_WithMatchingPlaceholders(string fileName)
    {
        var english = LoadResx("Strings.resx");
        var localized = LoadResx(fileName);

        foreach (var key in Keys)
        {
            Assert.True(localized.ContainsKey(key), $"{fileName} does not declare {key}");
            Assert.False(string.IsNullOrWhiteSpace(localized[key]), $"{fileName}: {key} is blank");
            Assert.Equal(english[key].Contains("{0}"), localized[key].Contains("{0}"));
        }
    }

    private static Dictionary<string, string> LoadResx(string fileName)
    {
        var path = Path.Combine(RepoRoot(), "remex.desktop", "Localization", fileName);
        Assert.True(File.Exists(path), $"Not found: {path}");

        return XDocument.Load(path).Root!
            .Elements("data")
            .Where(d => d.Attribute("name") is not null)
            .ToDictionary(
                d => d.Attribute("name")!.Value,
                d => d.Element("value")?.Value ?? string.Empty);
    }

    private static string RepoRoot([CallerFilePath] string thisSourceFile = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisSourceFile)!, "..", ".."));
}
