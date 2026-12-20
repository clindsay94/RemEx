using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Remex.Desktop.Services;
using Remex.Desktop.ViewModels;
using Xunit;

namespace Remex.Desktop.Tests.Views;

/// <summary>
/// Settings, About, Personalize and field-shape rows of the UI polish ledger (RemEx-a17sh.2):
/// L-024, L-025, L-027, L-030, L-035 and L-037. Logs and Remote desktop rows have headless renders
/// in remex.desktop.render.tests.
/// </summary>
public class PolishLedgerPartCTests
{
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    private static string ViewText(string relative) =>
        File.ReadAllText(Path.Combine(RepoRoot(), "remex.desktop", "Views", relative));

    private static XDocument View(string relative) => XDocument.Parse(ViewText(relative));

    private static string Attr(XElement e, string name) => e.Attribute(name)?.Value ?? string.Empty;

    [Fact]
    public void TheHostLinksIdleConnected_IsNotShownUnderThePhonesPresence()
    {
        var connection = new ConnectionViewModel { IsConnected = true, StatusText = LocalizationService.Instance["Status_Connected"] };
        connection.HasStatusDetail.Should().BeFalse("L-024: the card read \"No phone connected\" over a bare \"Connected\"");

        connection.StatusText = LocalizationService.Instance["Status_OwnHostOnly"];
        connection.HasStatusDetail.Should().BeTrue("any other status, a pairing failure included, is still the card's record");

        connection.StatusText = LocalizationService.Instance["Status_Connected"];
        connection.IsConnected = false;
        connection.HasStatusDetail.Should().BeTrue("with the host link down, this line is all the card says about the host");

        var line = View("SettingsView.axaml").Descendants(Avalonia + "TextBlock")
            .Single(t => Attr(t, "Text") == "{Binding Connection.StatusText}");
        Attr(line, "IsVisible").Should().Be("{Binding Connection.HasStatusDetail}");
    }

    [Fact]
    public void ThePairedDeviceDot_SitsOnTheNameLine()
    {
        var dot = View("SettingsView.axaml").Descendants(Avalonia + "Ellipse")
            .Single(e => Attr(e, "AutomationProperties.Name") == "{Binding StatusAccessibleName}");
        Attr(dot, "VerticalAlignment").Should().Be("Top", "L-025: centred, the dot floated beside the Rename buttons");
    }

    [Fact]
    public void AboutShowsTheBrandMarkTheWayHomeDoes()
    {
        var mark = View("AboutView.axaml").Descendants().Single(e => e.Name.LocalName == "BrandMark");
        var frame = mark.Parent!;
        Attr(frame, "CornerRadius").Should().Be("{DynamicResource CornerRadiusLarge}",
            "L-027: a circle clip cut into the logo's frame bands; Home rounds it with CornerRadiusLarge");
    }

    [Fact]
    public void BuildIds_ShareOneLineOfTextWithTheirLabel()
    {
        var view = View("AboutView.axaml");
        foreach (var binding in new[] { "{Binding ClientBuildId}", "{Binding HostBuildId}" })
        {
            var hash = view.Descendants(Avalonia + "Run").Single(r => Attr(r, "Text") == binding);
            var line = hash.Parent!;
            line.Name.Should().Be(Avalonia + "SelectableTextBlock", "the hash stays selectable");
            line.Elements(Avalonia + "Run").Should().Contain(r => Attr(r, "Text") == "{local:Localize About_BuildId}",
                "L-035: label and hash in one text block share a size and a baseline");
            Attr(line, "FontSize").Should().Be("{DynamicResource Typo.Caption.FontSize}");
            Attr(hash, "FontSize").Should().BeEmpty("a size of its own made the hash smaller than its label");
        }
    }

    [Fact]
    public void ThePersonalizeHeader_StartsBelowTheCaptionButtons()
    {
        var chrome = File.ReadAllText(Path.Combine(RepoRoot(), "remex.desktop", "Themes", "Chrome", "WindowChrome.axaml"));
        var captionHeight = double.Parse(Regex.Match(chrome, @"x:Key=""CaptionButtonHeight"">(?<v>[\d.]+)<").Groups["v"].Value,
            System.Globalization.CultureInfo.InvariantCulture);

        var header = View("ShellView.axaml").Descendants(Avalonia + "Border").Single(b => Attr(b, "Name") == "SettingsSheetHeader");
        var padding = Attr(header, "Padding").Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        padding.Should().HaveCount(4);
        padding[1].Should().BeGreaterThanOrEqualTo(captionHeight + 8,
            "L-030: the sheet spans the title bar row, and its close button sat under the window's");
    }

    [Fact]
    public void TheThreeSearchBoxes_ShareOneShape_AndSeedMatchesTheFieldsBesideIt()
    {
        var searches = new[]
        {
            ("TaskManagerView.axaml", "TaskMgr_SearchPlaceholder"),
            ("DiagnosticLogsView.axaml", "Logs_SearchWatermark"),
            ("FileTransferView.axaml", "FileTransfer_SearchWatermark"),
        }.Select(s => View(s.Item1).Descendants(Avalonia + "TextBox")
            .Single(t => Attr(t, "PlaceholderText") == $"{{local:Localize {s.Item2}}}")).ToList();

        searches.Select(t => Attr(t, "Classes")).Distinct().Should().ContainSingle(
            "L-037: Logs' search was a labelled outline field while Processes and Files used the placeholder field");
        searches.Should().OnlyContain(t => Attr(t, "UseFloatingPlaceholder") == string.Empty);

        var colour = View(Path.Combine("Personalize", "PersonalizeColourTab.axaml"));
        var seed = colour.Descendants(Avalonia + "TextBox").Single(t => Attr(t, "Text") == "{Binding CustomAccentHex}");
        Attr(seed, "Classes").Should().Be("outline");
        Attr(seed, "UseFloatingPlaceholder").Should().Be("True", "the Base mode and Source pickers beside it carry floating labels");
        seed.Attributes().Should().Contain(a => a.Name.LocalName == "TextFieldAssist.Label");
    }
}
