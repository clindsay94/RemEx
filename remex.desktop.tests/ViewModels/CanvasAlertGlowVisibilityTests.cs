using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Remex.Desktop.Services;
using Remex.Desktop.ViewModels;
using Xunit;

namespace Remex.Desktop.Tests.ViewModels;

/// <summary>
/// The Canvas alert glow is an infinite animation, so like every other one it stops while the window is hidden to the
/// tray or minimized (perf audit P0-2, RemEx-ctcxv.13).
/// </summary>
public sealed class CanvasAlertGlowVisibilityTests : System.IDisposable
{
    private const string AvaloniaNs = "https://github.com/avaloniaui";
    private readonly string _tempDir = Directory.CreateTempSubdirectory("remex-canvas-glow-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* best-effort cleanup */ }
    }

    [Fact]
    public async Task TheCanvasFollowsTheShellsWindowVisibility()
    {
        var theme = new ThemeService { PostToUiThread = action => action() };
        var layout = new DashboardLayoutService(Path.Combine(_tempDir, "dashboard_layout.json"), theme);
        await layout.LoadAsync();
        var connection = new ConnectionViewModel();
        var shell = new ShellViewModel(
            layout,
            theme,
            connection,
            new ServiceCollection().AddLogging()
                .AddSingleton<SensorAlertStore>()
                .AddSingleton<SensorAlertTracker>()
                .BuildServiceProvider());
        using var vm = new CanvasDashboardViewModel(connection, layout, shell, new SensorAlertStore(), new SensorAlertTracker());
        var raised = new List<string?>();
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        shell.IsWindowVisible = false;

        vm.IsWindowVisible.Should().BeFalse();
        raised.Should().Contain(nameof(CanvasDashboardViewModel.IsWindowVisible));
    }

    [Fact]
    public void EveryInfiniteAnimationOnTheCanvas_IsGatedOnTheWindowBeingVisible()
    {
        var doc = XDocument.Load(Path.Combine(RepoRoot(), "remex.desktop", "Views", "CanvasView.axaml"));

        ((string?)doc.Root!.Attribute("Classes.window-visible")).Should().Be("{Binding IsWindowVisible}");
        var infinite = doc.Descendants(XName.Get("Style", AvaloniaNs))
            .Where(s => s.Descendants(XName.Get("Animation", AvaloniaNs)).Any(a => (string?)a.Attribute("IterationCount") == "Infinite"))
            .Select(s => (string?)s.Attribute("Selector"))
            .ToList();

        infinite.Should().NotBeEmpty("the test is blind unless it finds the alert glow");
        infinite.Should().OnlyContain(selector => selector != null && selector.Contains(".window-visible"));
    }

    private static string RepoRoot([CallerFilePath] string thisSourceFile = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisSourceFile)!, "..", ".."));
}
