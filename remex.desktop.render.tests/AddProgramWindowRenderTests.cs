using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Remex.Core.Services;
using Remex.Desktop.Services;
using Remex.Desktop.ViewModels;
using Remex.Desktop.Views;

namespace Remex.Desktop.Render.Tests;

/// <summary>
/// L-031/L-032 (RemEx-a17sh.2): the heading was drawn under the title bar's caption and buttons, and "Browse..." was a
/// borderless text button whose words sat 40 px in while the fields sat at 24.
/// </summary>
public sealed class AddProgramWindowRenderTests
{
    [AvaloniaFact]
    public void TheHeadingClearsTheTitleBar_AndBrowseSitsOnTheFieldsLine()
    {
        var previous = App.Services;
        App.SetServicesForTests(new ServiceCollection()
            .AddSingleton(new AddProgramViewModel(new IconExtractionService()))
            .BuildServiceProvider());
        var window = new AddProgramWindow();
        try
        {
            window.Show();
            for (var i = 0; i < 20; i++)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(10);
            }

            var t = LocalizationService.Instance;
            var heading = window.GetVisualDescendants().OfType<TextBlock>().Single(b => b.Text == t["AddProgram_Header"] && b.IsEffectivelyVisible);
            heading.TranslatePoint(default, window)!.Value.Y.Should().BeGreaterThanOrEqualTo(window.ExtendClientAreaTitleBarHeightHint,
                "the client area runs under the title bar, so the heading has to start below it");

            var field = window.GetVisualDescendants().OfType<TextBox>().First();
            var browse = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == t["Btn_Browse"]);
            browse.TranslatePoint(default, window)!.Value.X.Should().BeApproximately(field.TranslatePoint(default, window)!.Value.X, 1);
            browse.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PART_RootBorder").BorderThickness.Left
                .Should().BeGreaterThan(0, "a visible edge is what puts the button on the fields' line, not just its hit box");
        }
        finally
        {
            window.Close();
            App.SetServicesForTests(previous);
        }
    }
}
