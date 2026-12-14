using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Remex.Desktop.Tests.Services;

/// <summary>
/// The FFmpeg in the Windows installer (RemEx-lycq5.5) is pinned in <c>installer/ffmpeg-bundle.psd1</c>. Connor's
/// call on 2026-12-13: an LGPL build from a dated FFmpeg-Builds release, verified by SHA-256. A GPL or nonfree
/// build, or a moving <c>latest</c> URL, would change what RemEx may legally ship or what it actually ships.
/// </summary>
public sealed class FFmpegBundlePinTests
{
    private static string RepoRoot([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", ".."));

    private static Dictionary<string, string> ReadPin()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "installer", "ffmpeg-bundle.psd1"));
        var pin = Regex.Matches(text, @"^\s*(\w+)\s*=\s*'([^']*)'", RegexOptions.Multiline)
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);
        pin.Should().ContainKeys(["Url", "Sha256", "ReleaseTag", "Version", "Branch"], "the scan must see the pin it checks");
        return pin;
    }

    [Fact]
    public void ThePinIsAnLgplBuildFromADatedRelease()
    {
        var pin = ReadPin();
        var url = pin["Url"];
        var file = url[(url.LastIndexOf('/') + 1)..];

        pin["ReleaseTag"].Should().MatchRegex(@"^autobuild-\d{4}-\d{2}-\d{2}-\d{2}-\d{2}$");
        url.Should().StartWith("https://github.com/").And.Contain($"/releases/download/{pin["ReleaseTag"]}/");
        file.Should().MatchRegex(@"-win64-lgpl(-shared)?-\d+\.\d+\.zip$", "a gpl build must never be bundled");
        file.Should().StartWith($"ffmpeg-{pin["Version"]}-").And.EndWith($"-{pin["Branch"]}.zip");
        pin["Sha256"].Should().MatchRegex("^[0-9a-f]{64}$");
    }

    [Fact]
    public void TheInstallerNamesTheBundledFilesSoAMissingOneFailsTheCompile()
    {
        var iss = File.ReadAllText(Path.Combine(RepoRoot(), "installer", "RemEx.iss"));

        foreach (var name in new[] { @"\ffmpeg.exe", @"\licenses\FFmpeg-NOTICE.txt", @"\licenses\FFmpeg-LICENSE.txt", @"\licenses\GPL-3.0.txt" })
            iss.Should().Contain($"Source: \"{{#SourceDir}}{name}\"");
        File.Exists(Path.Combine(RepoRoot(), "installer", "licenses", "GPL-3.0.txt")).Should().BeTrue();
    }
}
