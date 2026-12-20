using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Remex.Desktop.Services;
using Xunit;

namespace Remex.Desktop.Tests.Scripts;

/// <summary>
/// scripts/ui-palette-sweep.ps1 keeps its own copy of the names <c>--view</c> accepts, to reject a
/// <c>-Views</c> typo before capturing. A name the app gains or drops without the script following
/// would either refuse a real view or silently capture Home under the wrong file name.
/// </summary>
public class PaletteSweepViewNamesTests
{
    [Fact]
    public void TheScriptsViewListMatchesTheAppsViewTargets()
    {
        var scriptNames = ArrayLiteral("launchableViews");
        var appNames = StartupViewArgument.Navigators.Keys
            .Append(StartupViewArgument.PhoneWindowViewName)
            .ToList();

        scriptNames.Should().NotBeEmpty("the script's $launchableViews list was not found or is empty");
        appNames.Should().NotBeEmpty("StartupViewArgument.Navigators is empty");

        // Exact case: the script compares with -cnotcontains.
        scriptNames.Should().BeEquivalentTo(appNames,
            "ui-palette-sweep.ps1's $launchableViews must list exactly StartupViewArgument.Navigators plus PhoneWindow");
        scriptNames.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void EveryDefaultViewIsOneTheAppOpens()
    {
        var defaults = ArrayLiteral("defaultViews");
        var launchable = ArrayLiteral("launchableViews");

        defaults.Should().NotBeEmpty("the script's $defaultViews list was not found or is empty");
        defaults.Should().BeSubsetOf(launchable);
    }

    private static string[] ArrayLiteral(string variable)
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "ui-palette-sweep.ps1"));
        var match = Regex.Match(text, $@"(?m)^\s*\${variable}\s*=\s*@\(([^)]*)\)");
        if (!match.Success)
            return [];

        return Regex.Matches(match.Groups[1].Value, "'([^']+)'").Select(m => m.Groups[1].Value).ToArray();
    }

    private static string RepoRoot([CallerFilePath] string thisSourceFile = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisSourceFile)!, "..", ".."));
}
