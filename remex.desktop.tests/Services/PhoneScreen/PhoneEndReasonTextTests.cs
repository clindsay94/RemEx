using System.Runtime.CompilerServices;
using System.Xml.Linq;
using FluentAssertions;
using Remex.Desktop.Services.PhoneScreen;

namespace Remex.Desktop.Tests.Services.PhoneScreen;

/// <summary>
/// The code-to-text table in docs/PLAN-PHONE-WINDOW-PHASE-1.md ("What the PC shows for each code"), and every
/// PhoneWindow_ string in all nine PC languages.
/// </summary>
public class PhoneEndReasonTextTests
{
    private static readonly string[] LocaleFiles =
    [
        "Strings.resx", "Strings.es.resx", "Strings.fr.resx", "Strings.hi.resx", "Strings.id.resx",
        "Strings.pl.resx", "Strings.pt-BR.resx", "Strings.tr.resx", "Strings.uk.resx",
    ];

    // Every string the phone window, its tray item and its card use (C-T4).
    private static readonly string[] AllKeys =
    [
        "PhoneWindow_Title", "PhoneWindow_NoPhone", "PhoneWindow_Ready", "PhoneWindow_ShowMyPhone",
        "PhoneWindow_TryAgain", "PhoneWindow_Stop", "PhoneWindow_Waiting", "PhoneWindow_LiveName",
        "PhoneWindow_FfmpegMissingWindows", "PhoneWindow_FfmpegMissingLinux", "PhoneWindow_MirrorLoop",
        "PhoneWindow_KeepOnTop", "PhoneWindow_PictureQuality", "PhoneWindow_PresetSharp",
        "PhoneWindow_PresetBalanced", "PhoneWindow_PresetBatterySaver", "PhoneWindow_CardDescription",
        "PhoneWindow_Open", "PhoneWindow_Shortcut", "PhoneWindow_ChangeShortcut", "PhoneWindow_ShortcutCapture",
        "PhoneWindow_ShortcutInUse", "PhoneWindow_ShortcutLinux", "PhoneWindow_PresetHint",
        "PhoneWindow_EndDeclined", "PhoneWindow_EndBusy", "PhoneWindow_EndUnsupported", "PhoneWindow_EndLocked",
        "PhoneWindow_EndBattery", "PhoneWindow_EndThermal", "PhoneWindow_EndTimeout",
        "PhoneWindow_EndDisconnected", "PhoneWindow_EndStoppedOnPhone", "PhoneWindow_EndIdle",
        "PhoneWindow_EndOther",
    ];

    public static TheoryData<string, string> KnownReasons => new()
    {
        { "declined", "PhoneWindow_EndDeclined" },
        { "busy", "PhoneWindow_EndBusy" },
        { "unsupported", "PhoneWindow_EndUnsupported" },
        { "locked", "PhoneWindow_EndLocked" },
        { "battery", "PhoneWindow_EndBattery" },
        { "thermal", "PhoneWindow_EndThermal" },
        { "expired", "PhoneWindow_EndTimeout" },
        { "timeout", "PhoneWindow_EndTimeout" },
        { "disconnected", "PhoneWindow_EndDisconnected" },
        { "not_connected", "PhoneWindow_EndDisconnected" },
        { "user", "PhoneWindow_EndStoppedOnPhone" },
        { "system", "PhoneWindow_EndStoppedOnPhone" },
        { "idle", "PhoneWindow_EndIdle" },
        { "pc", "PhoneWindow_Ready" },
        { "closed", "PhoneWindow_Ready" },
        { "replaced", "PhoneWindow_Ready" },
        { "decoder_missing", OperatingSystem.IsWindows() ? "PhoneWindow_FfmpegMissingWindows" : "PhoneWindow_FfmpegMissingLinux" },
    };

    [Theory]
    [MemberData(nameof(KnownReasons))]
    public void EveryKnownReasonHasItsOwnKey(string reason, string expectedKey)
    {
        var english = LoadResx("Strings.resx");

        var key = PhoneEndReasonText.KeyFor(reason);

        key.Should().Be(expectedKey);
        english.Should().ContainKey(key);
        english[key].Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("uplink")]
    [InlineData("error")]
    [InlineData("protocol")]
    [InlineData("decoder_failed")]
    [InlineData("unknown")]
    [InlineData("a_code_added_later")]
    [InlineData("LOCKED")]
    [InlineData("")]
    [InlineData(null)]
    public void AnUnknownReasonGetsTheFallback(string? reason)
    {
        PhoneEndReasonText.KeyFor(reason).Should().Be("PhoneWindow_EndOther");
    }

    [Fact]
    public void TheFallbackIsNotAnyKnownReasonsText()
    {
        foreach (var row in KnownReasons)
            ((string)row[1]).Should().NotBe("PhoneWindow_EndOther");
    }

    [Fact]
    public void EveryPhoneWindowKeyExistsInAllNineFiles()
    {
        var english = LoadResx("Strings.resx");
        var declared = english.Keys.Where(k => k.StartsWith("PhoneWindow_", StringComparison.Ordinal)).ToList();
        declared.Should().NotBeEmpty("or the loop below checks nothing");
        declared.Should().Contain(AllKeys);

        foreach (var file in LocaleFiles)
        {
            var strings = LoadResx(file);
            foreach (var key in declared)
            {
                strings.Should().ContainKey(key, $"{file} must declare {key}");
                strings[key].Should().NotBeNullOrWhiteSpace($"{file}: {key} is blank");
                strings[key].Contains("{0}").Should().Be(english[key].Contains("{0}"), $"{file}: {key} placeholders");
            }
        }
    }

    private static Dictionary<string, string> LoadResx(string fileName)
    {
        var path = Path.Combine(RepoRoot(), "remex.desktop", "Localization", fileName);
        File.Exists(path).Should().BeTrue($"Not found: {path}");

        return XDocument.Load(path).Root!
            .Elements("data")
            .Where(d => d.Attribute("name") is not null)
            .ToDictionary(d => d.Attribute("name")!.Value, d => d.Element("value")?.Value ?? string.Empty);
    }

    private static string RepoRoot([CallerFilePath] string thisSourceFile = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisSourceFile)!, "..", "..", ".."));
}
