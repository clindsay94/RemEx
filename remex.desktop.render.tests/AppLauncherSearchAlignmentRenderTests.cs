using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using Material.Styles.Controls;
using Remex.Core.Models;
using Remex.Desktop.Views;

namespace Remex.Desktop.Render.Tests;

/// <summary>
/// L-013/L-014 (RemEx-a17sh.2): six fixed-width tiles left an 80 px band under the right end of the search box, so the
/// two did not line up; and each tile's action row rested at 0.35 opacity, barely visible on every palette.
/// </summary>
public sealed class AppLauncherSearchAlignmentRenderTests
{
    private static void Pump(int rounds = 20)
    {
        for (var i = 0; i < rounds; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
    }

    [AvaloniaTheory]
    [InlineData(1200)]
    [InlineData(1500)]
    public void TheSearchBox_SpansExactlyTheTileRowBelowIt(double width)
    {
        var view = new AppLauncherView();
        var window = new Window { Width = width, Height = 800, Content = view };
        window.Show();
        view.FindControl<ItemsControl>("LauncherGrid")!.ItemsSource = Enumerable.Range(0, 20)
            .Select(i => new AppEntry(Guid.NewGuid(), $"App {i}", $@"C:\Apps\app{i}.exe", "#6C4CFF", null, i))
            .ToList();
        Pump();

        var search = view.GetVisualDescendants().OfType<TextBox>().First();
        var tiles = view.GetVisualDescendants().OfType<Card>().Where(c => c.Classes.Contains("launcher-card")).ToList();
        tiles.Should().HaveCountGreaterThan(6);
        var firstRowTop = tiles.Min(c => Top(c, window));
        var firstRow = tiles.Where(c => Math.Abs(Top(c, window) - firstRowTop) < 1).ToList();

        Left(search, window).Should().BeApproximately(firstRow.Min(c => Left(c, window)), 1, "the box starts where the first tile starts");
        (Left(search, window) + search.Bounds.Width).Should().BeApproximately(
            firstRow.Max(c => Left(c, window) + c.Bounds.Width), 1, "and ends where the row's last tile ends");
        window.Close();
    }

    [AvaloniaFact]
    public void ATilesActionRow_IsReadableBeforeTheCardIsHovered()
    {
        var view = new AppLauncherView();
        var window = new Window { Width = 1200, Height = 800, Content = view };
        window.Show();
        view.FindControl<ItemsControl>("LauncherGrid")!.ItemsSource =
            new[] { new AppEntry(Guid.NewGuid(), "App", @"C:\Apps\app.exe", "#6C4CFF", null) };
        Pump();

        var actions = view.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("card-actions"));
        actions.Opacity.Should().BeGreaterThanOrEqualTo(0.6);
        window.Close();
    }

    private static double Left(Visual v, Visual root) => v.TranslatePoint(default, root)!.Value.X;
    private static double Top(Visual v, Visual root) => v.TranslatePoint(default, root)!.Value.Y;
}
