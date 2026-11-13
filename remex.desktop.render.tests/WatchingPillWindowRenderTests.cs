using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using FluentAssertions;
using Remex.Desktop.Views;

namespace Remex.Desktop.Render.Tests;

/// <summary>
/// The watching pill (RemEx-vvzv5) against the real App resources: it opens ownerless and without
/// taking the foreground, paints the viewing line, and a click on Stop runs the stop path once.
/// </summary>
public sealed class WatchingPillWindowRenderTests
{
    private const string Line = "Pixel 9 is viewing this screen";

    private static (WatchingPillWindow Window, Func<int> Stops) Open()
    {
        var stops = 0;
        var window = new WatchingPillWindow
        {
            ViewingText = Line,
            AnimateFades = false,
            StopRequested = () =>
            {
                stops++;
                return Task.CompletedTask;
            },
        };
        window.PlaceOn(new PixelRect(0, 0, 1920, 1040), 1);
        window.ShowPassive();
        Dispatcher.UIThread.RunJobs();
        return (window, () => stops);
    }

    [AvaloniaFact]
    public void ItShowsTheViewingLineOwnerlessAndPaints()
    {
        var (window, _) = Open();

        window.Owner.Should().BeNull("the pill must not depend on the main window existing");
        window.Topmost.Should().BeTrue();
        window.ShowActivated.Should().BeFalse();
        window.IsVisible.Should().BeTrue();

        var text = window.FindControl<TextBlock>("ViewingTextBlock");
        text.Should().NotBeNull();
        text!.Text.Should().Be(Line);
        text.IsEffectivelyVisible.Should().BeTrue();
        text.Bounds.Width.Should().BeGreaterThan(0, "the line must actually be laid out, not collapsed");

        var frame = window.CaptureRenderedFrame();
        frame.Should().NotBeNull();
        var pixels = FramePixels.From(frame!);
        pixels.DistinctQuantisedColours(new PixelRect(0, 0, pixels.Size.Width, pixels.Size.Height))
            .Should().BeGreaterThan(1, "a pill with a dot, a line and a button cannot be one flat colour");

        window.Dismiss(immediate: true);
    }

    [AvaloniaFact]
    public void ClickingStopRunsTheStopPathExactlyOnce()
    {
        var (window, stops) = Open();
        var stop = window.FindControl<Button>("StopButton");
        stop.Should().NotBeNull();
        stop!.Focusable.Should().BeFalse();

        var centre = stop.TranslatePoint(new Point(stop.Bounds.Width / 2, stop.Bounds.Height / 2), window);
        centre.Should().NotBeNull("the Stop button must be laid out inside the pill");
        window.MouseDown(centre!.Value, MouseButton.Left);
        window.MouseUp(centre.Value, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        stops().Should().Be(1, "one click on Stop is one stop");
        stop.IsFocused.Should().BeFalse("Stop must not pull focus into the pill");

        window.Dismiss(immediate: true);
    }

    [AvaloniaFact]
    public void StopWithNothingWiredIsANoOp()
    {
        var window = new WatchingPillWindow { ViewingText = Line, AnimateFades = false };
        window.PlaceOn(new PixelRect(0, 0, 1920, 1040), 1);
        window.ShowPassive();
        Dispatcher.UIThread.RunJobs();
        var stop = window.FindControl<Button>("StopButton")!;

        var act = () =>
        {
            stop.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        };

        act.Should().NotThrow();
        window.Dismiss(immediate: true);
    }

    [AvaloniaFact]
    public void DismissClosesThePill()
    {
        var (window, stops) = Open();

        window.Dismiss(immediate: true);
        Dispatcher.UIThread.RunJobs();

        window.IsVisible.Should().BeFalse();
        stops().Should().Be(0, "hiding the pill is not a stop");
    }
}
