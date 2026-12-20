using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using Material.Icons.Avalonia;
using Material.Styles.Controls;
using Microsoft.Extensions.Logging;
using Remex.Core.Logging;
using Remex.Desktop.ViewModels;
using Remex.Desktop.Views;

namespace Remex.Desktop.Render.Tests;

/// <summary>Logs and Remote desktop rows of the UI polish ledger (RemEx-a17sh.2): L-021, L-022, L-029.</summary>
public sealed class LogsAndRemoteDesktopPolishRenderTests
{
    private static (Window Window, DiagnosticLogsView View) ShowLogs(ShellRenderFixture shell, LogEntry entry)
    {
        var vm = new DiagnosticLogsViewModel(shell.ViewModel);
        vm.VisibleEntries.Clear();
        vm.VisibleEntries.Add(entry);
        var view = new DiagnosticLogsView { DataContext = vm };
        var window = new Window { Width = 1200, Height = 800, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, view);
    }

    [AvaloniaFact]
    public async Task AWrappedLogEntry_KeepsItsLevelIconOnTheFirstLine()
    {
        using var shell = await ShellRenderFixture.CreateAsync();
        var message = string.Join(" ", Enumerable.Repeat("Advertising RemEx mDNS on 2601:282:80:3a10::383d,", 12));
        var (window, view) = ShowLogs(shell, new LogEntry(DateTime.Now, LogLevel.Information, "Remex.Agent.Services.Net", message, null));

        var icon = view.GetVisualDescendants().OfType<MaterialIcon>().Single(i => i.FindAncestorOfType<ListBoxItem>() != null);
        var row = (Grid)icon.Parent!;
        var stamp = row.Children.OfType<TextBlock>().First(t => Grid.GetColumn(t) == 1);
        var text = row.Children.OfType<TextBlock>().First(t => Grid.GetColumn(t) == 4);

        // The timestamp stretches to the row's height; its desired height is one line.
        var lineHeight = stamp.DesiredSize.Height;
        text.Bounds.Height.Should().BeGreaterThan(lineHeight * 2.5, "the message must wrap for this test to mean anything");
        var iconCentre = icon.Bounds.Top + icon.Bounds.Height / 2;
        var lineCentre = stamp.Bounds.Top + lineHeight / 2;
        iconCentre.Should().BeApproximately(lineCentre, 3, "L-021: the icon sat in the middle of a wrapped entry, not on its first line");
        window.Close();
    }

    [AvaloniaFact]
    public async Task TheLogListSurface_DrawsNoGlowForTheTabToSquareOff()
    {
        using var shell = await ShellRenderFixture.CreateAsync();
        var (window, view) = ShowLogs(shell, new LogEntry(DateTime.Now, LogLevel.Information, "c", "m", null));

        static BoxShadows Shadow(Card card) => card.GetVisualDescendants().OfType<Border>()
            .First(b => b.Name == "PART_BackgroundBorder").BoxShadow;

        var cards = view.GetVisualDescendants().OfType<Card>().ToList();
        var page = cards.First(c => !c.Classes.Contains("surface"));
        Shadow(page).Count.Should().BeGreaterThan(0, "the page card keeps its glow; finding none means this probe is blind");

        var surfaces = cards.Where(c => c.Classes.Contains("surface")).ToList();
        surfaces.Should().NotBeEmpty("the live tab hosts the log list in a surface card");
        foreach (var surface in surfaces)
        {
            Shadow(surface).Count.Should().Be(0, "L-022: the tab clips square, so a glow here showed as square corners");
            ((IPseudoClasses)surface.Classes).Set(":pointerover", true);
            Dispatcher.UIThread.RunJobs();
            Shadow(surface).Count.Should().Be(0, "the app-wide hover step must not bring the glow back");
        }
        window.Close();
    }

    [AvaloniaFact]
    public async Task TheRemoteDesktopToolbar_FitsA1200pxWindowWithoutScrolling()
    {
        using var shell = await ShellRenderFixture.CreateAsync();
        var vm = new RemoteDesktopViewModel(new ConnectionViewModel(), shell.ViewModel);
        var view = new RemoteDesktopView { DataContext = vm };
        var window = new Window { Width = 1200, Height = 800, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var toolbar = view.GetVisualDescendants().OfType<Card>().First();
        toolbar.GetVisualDescendants().OfType<ScrollBar>().Where(s => s.IsEffectivelyVisible && s.Orientation == Avalonia.Layout.Orientation.Horizontal)
            .Should().BeEmpty("L-029: a horizontal scrollbar sat under the Display picker");

        var controls = toolbar.GetVisualDescendants().OfType<Control>()
            .Where(c => (c is Button or ComboBox or Slider) && c.IsEffectivelyVisible)
            .ToList();
        controls.Should().HaveCountGreaterThanOrEqualTo(8, "Start, Display, Refresh, Quality, Scale, FPS, Apply and the tool buttons");
        foreach (var control in controls)
        {
            var right = control.TranslatePoint(new Point(control.Bounds.Width, 0), window)!.Value.X;
            right.Should().BeLessThanOrEqualTo(1200.5, $"{control.GetType().Name} '{(control as ContentControl)?.Content}' must not run off the window");
        }
        window.Close();
    }
}
