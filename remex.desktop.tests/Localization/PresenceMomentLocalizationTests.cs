using System.IO;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace Remex.Desktop.Tests.Localization;

/// <summary>
/// Every string the arrival and departure moments show exists in all nine languages (RemEx-d1od5).
/// Pinned directly rather than left to check-localization.ps1, whose baseline can absorb a new miss.
/// </summary>
public class PresenceMomentLocalizationTests
{
    // Formats the phone's name.
    private const string NamedArrival = "PresenceMoment_ArrivalMessage";

    // Formats nothing: it is the fallback when no phone has reported a name.
    private const string GenericArrival = "PresenceMoment_ArrivalMessageGeneric";

    private static readonly string[] Keys =
    [
        "PresenceMoment_ArrivalTitle",
        NamedArrival,
        GenericArrival,
        "PresenceMoment_DepartureTitle",
        "PresenceMoment_DepartureMessage",
        "PresenceMoment_LockAction",
        "PresenceMoment_RoutineAction",
        "Settings_ArrivalMoments",
        "Settings_ArrivalMomentsHint",
        "Settings_DepartureLockToast",
        "Settings_DepartureLockToastHint",
    ];

    // Short labels and setting names that are never formatted.
    private static readonly string[] Plain =
    [
        GenericArrival,
        "PresenceMoment_LockAction",
        "PresenceMoment_RoutineAction",
        "Settings_ArrivalMoments",
        "Settings_ArrivalMomentsHint",
        "Settings_DepartureLockToast",
        "Settings_DepartureLockToastHint",
    ];

    [Fact]
    public void EnglishDeclaresEveryKey_WithThePlaceholdersItsCallersFill()
    {
        var english = LoadResx("Strings.resx");

        foreach (var key in Keys)
        {
            Assert.True(english.ContainsKey(key), $"Strings.resx does not declare {key}");
            Assert.False(string.IsNullOrWhiteSpace(english[key]), $"Strings.resx: {key} is blank");
        }

        Assert.Contains("{0}", english[NamedArrival]);
        foreach (var key in Plain)
            Assert.False(english[key].Contains("{0}"), $"Strings.resx: {key} has a placeholder nothing fills");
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
