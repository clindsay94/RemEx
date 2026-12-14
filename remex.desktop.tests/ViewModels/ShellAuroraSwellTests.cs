using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Remex.Desktop.Tests.ViewModels;

/// <summary>
/// <c>ShellViewModel.ShowAuroraSwell</c> (RemEx-d1od5): the arrival swell is skipped under reduced
/// motion and while the window is hidden. A source scan for the same reason as
/// <see cref="ShellPresencePulseTests"/>: nothing in this suite constructs a ShellViewModel.
/// </summary>
public class ShellAuroraSwellTests
{
    [Fact]
    public void TriggerAuroraSwellExists()
    {
        ShellViewModelSource().Should().MatchRegex(@"public void TriggerAuroraSwell\(\s*\)",
            "the presenter starts the swell through ShellViewModel.TriggerAuroraSwell()");
    }

    [Fact]
    public void TheSwellRespectsReducedMotionAndAHiddenWindow()
    {
        // Both gate: the trigger drops a request that cannot play, and the flag turns a playing swell off
        // when reduced motion is switched on or the window is hidden part-way through.
        var source = ShellViewModelSource();
        var trigger = ExtractMethod(source, "TriggerAuroraSwell");
        var flag = Regex.Match(source, @"public bool ShowAuroraSwell\s*=>.*?;", RegexOptions.Singleline);
        flag.Success.Should().BeTrue("ShowAuroraSwell moved, was renamed, or changed shape — update this test");

        foreach (var gate in new[] { trigger, flag.Value })
        {
            gate.Should().Contain("IsReducedMotion", "reduced motion gets the toast only, no swell");
            gate.Should().Contain("IsWindowVisible", "a hidden window plays no swell");
        }
    }

    private static string ExtractMethod(string source, string methodName)
    {
        var match = Regex.Match(source, $@"{Regex.Escape(methodName)}\s*\([^)]*\)\s*\{{.*?\n    \}}",
            RegexOptions.Singleline);
        match.Success.Should().BeTrue($"{methodName} moved, was renamed, or changed shape — update this test");
        return match.Value;
    }

    private static string ShellViewModelSource([CallerFilePath] string f = "")
        => File.ReadAllText(Path.Combine(RepoRoot(f), "remex.desktop", "ViewModels", "ShellViewModel.cs"));

    private static string RepoRoot([CallerFilePath] string thisSourceFile = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisSourceFile)!, "..", ".."));
}
