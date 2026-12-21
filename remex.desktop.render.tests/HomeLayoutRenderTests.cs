using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using Material.Styles.Controls;
using Remex.Core.Models;
using Remex.Desktop.ViewModels;
using Remex.Desktop.Views;

namespace Remex.Desktop.Render.Tests;

/// <summary>
/// The Home rows of the UI polish ledger (RemEx-a17sh.2): L-002 card borders, L-003 sensor names,
/// L-004 one content column, L-005 the stray latency dash, L-006 the docked footer's backing.
/// </summary>
public sealed class HomeLayoutRenderTests
{
    private sealed record Opened(ShellRenderFixture Shell, HomeViewModel ViewModel, HomeView View, Window Window) : IDisposable
    {
        public void Dispose()
        {
            Window.Close();
            Shell.Dispose();
        }
    }

    private static async Task<Opened> OpenAsync(double cardBorder = 1)
    {
        var shell = await ShellRenderFixture.CreateAsync();
        if (cardBorder != 1)
        {
            shell.Theme.ApplyCustomization(new CustomizationSettings { CardBorderThickness = cardBorder });
            Dispatcher.UIThread.RunJobs();
        }
        var vm = new HomeViewModel(shell.ViewModel.Connection, shell.ViewModel);
        var view = new HomeView { DataContext = vm };
        var window = new Window { Width = 1280, Height = 800, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return new Opened(shell, vm, view, window);
    }

    private static StackPanel Sections(HomeView view) =>
        view.FindControl<StackPanel>("DashboardSections").Should().NotBeNull().And.Subject.As<StackPanel>();

    // 3 is Monolith's card border: the link row must not wrap its third card under it.
    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task EverySectionBelowTheHero_SharesOneColumn(double cardBorder)
    {
        using var home = await OpenAsync(cardBorder);
        var sections = Sections(home.View);

        var extents = sections.Children.Skip(1).Where(c => c.IsVisible)
            .Select(c => (Name: c.GetType().Name, Rect: VisibleExtent(c, sections)))
            .ToList();
        extents.Should().HaveCountGreaterThanOrEqualTo(4, "the stats strip, sensors, activity and links rows always show");

        var first = extents[0].Rect;
        first.Width.Should().BeApproximately(976, 0.5, "the window is wider than the column, so the column is at its full 976");
        foreach (var (name, rect) in extents)
        {
            rect.Left.Should().BeApproximately(first.Left, 0.5, $"{name} must start where the column starts");
            rect.Right.Should().BeApproximately(first.Right, 0.5, $"{name} must end where the column ends");
        }
    }

    [AvaloniaFact]
    public async Task NoHomeCard_DrawsOnlyALeftRule()
    {
        using var home = await OpenAsync();
        var cards = Sections(home.View).GetVisualDescendants().OfType<Card>().Where(c => c.IsEffectivelyVisible).ToList();
        cards.Should().HaveCountGreaterThanOrEqualTo(3, "the stats strip and the two empty-state cards show on a fresh profile");

        Application.Current!.TryFindResource("CardCornerRadius", out var token).Should().BeTrue();
        foreach (var card in cards)
        {
            var b = card.BorderThickness;
            (b.Left == b.Right && b.Top == b.Bottom && b.Left == b.Top && b.Left > 0).Should().BeTrue(
                $"every Home card draws a full border, not a lone left rule (found {b})");
        }

        cards.Count(c => c.CornerRadius == (CornerRadius)token!).Should().Be(cards.Count - 1,
            "every Home card but the stats strip's pill takes the card corner token");
    }

    [AvaloniaFact]
    public async Task PinnedSensorItems_AreNamedForTheSensor()
    {
        using var home = await OpenAsync();
        home.ViewModel.PinnedSensors.Add(new SensorViewModel { Name = "CPU Package" });
        Dispatcher.UIThread.RunJobs();

        var item = home.View.GetVisualDescendants().OfType<ListBoxItem>().Should().ContainSingle().Subject;
        AutomationProperties.GetName(item).Should().Be("CPU Package",
            "a screen reader read out Remex.Desktop.ViewModels.SensorViewModel before (L-003)");
    }

    [AvaloniaFact]
    public async Task TheLatencyLine_WaitsForAPhone_NotJustTheHostLink()
    {
        using var home = await OpenAsync();
        var presence = home.ViewModel.Presence;
        var wasAttached = presence.IsPhoneAttached;
        try
        {
            home.ViewModel.Connection.IsConnected = true;
            Dispatcher.UIThread.RunJobs();

            // No RunJobs from here: the presence singleton's own refresh would overwrite the value
            // set below, and the binding updates synchronously anyway.
            var latency = home.View.FindControl<TextBlock>("FooterLatency")!;
            presence.IsPhoneAttached = false;
            latency.IsVisible.Should().BeFalse("the host link alone left a bare dash under \"Waiting for a phone\" (L-005)");

            home.ViewModel.Connection.LatencyText = "—";
            presence.IsPhoneAttached = true;
            latency.IsVisible.Should().BeFalse("before the first measurement it was an unlabelled dash under \"Connected\" (L-043)");

            home.ViewModel.Connection.LatencyText = "12.5 ms";
            latency.IsVisible.Should().BeTrue("with a phone attached the latency is worth showing");
        }
        finally
        {
            presence.IsPhoneAttached = wasAttached;
        }
    }

    [AvaloniaFact]
    public async Task TheDockedFooter_HasAFullWidthBandWithATopEdge()
    {
        using var home = await OpenAsync();
        var band = home.View.FindControl<Border>("FooterBand");
        band.Should().NotBeNull("the footer row needs its own backing so the scroll content ends at an edge (L-006)");
        Grid.GetRow(band!).Should().Be(1);
        band!.Bounds.Width.Should().BeApproximately(home.View.Bounds.Width, 0.5, "the band spans the whole page");
        band.BorderThickness.Top.Should().BeGreaterThan(0);

        var footer = home.View.GetVisualDescendants().OfType<Card>().Single(c => c.Classes.Contains("footer-bar"));
        var footerTop = footer.TranslatePoint(default, home.View)!.Value.Y;
        var bandTop = band.TranslatePoint(default, home.View)!.Value.Y;
        footerTop.Should().BeGreaterThan(bandTop, "the phone card sits inside the band, below its top edge");
    }

    // A WrapPanel or StackPanel section is measured by what it draws, so the link row's -4 margins
    // (which only cancel its cards' own margins) do not count against it.
    private static Rect VisibleExtent(Control section, Visual relativeTo)
    {
        if (section is not Panel panel)
            return Translate(section, relativeTo);

        var children = panel.Children.Where(c => c.IsVisible).Select(c => Translate(c, relativeTo)).ToList();
        children.Should().NotBeEmpty();
        return children.Aggregate((a, b) => a.Union(b));
    }

    private static Rect Translate(Control control, Visual relativeTo) =>
        new(control.TranslatePoint(default, relativeTo)!.Value, control.Bounds.Size);
}
