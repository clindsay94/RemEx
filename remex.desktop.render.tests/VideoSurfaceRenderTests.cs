using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using FluentAssertions;
using Remex.Desktop.Controls;
using Remex.Desktop.Services.PhoneScreen;

namespace Remex.Desktop.Render.Tests;

/// <summary>
/// The phone window's video surface against the real renderer: frames are drawn letterboxed, a new size
/// replaces the bitmap, and nothing survives a clear.
/// </summary>
public sealed class VideoSurfaceRenderTests
{
    private const int WindowSize = 200;

    private static (Window Window, VideoSurface Surface, FrameMailbox Mailbox) Open()
    {
        var mailbox = new FrameMailbox();
        var surface = new VideoSurface { Mailbox = mailbox };
        var window = new Window
        {
            Width = WindowSize,
            Height = WindowSize,
            Background = Brushes.Black,
            Content = surface,
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, surface, mailbox);
    }

    private static byte[] Solid(int width, int height, Color color)
    {
        var bytes = new byte[width * height * 4];
        for (var i = 0; i < bytes.Length; i += 4)
        {
            bytes[i] = color.B;
            bytes[i + 1] = color.G;
            bytes[i + 2] = color.R;
            bytes[i + 3] = 255;
        }

        return bytes;
    }

    private static void Offer(FrameMailbox mailbox, int width, int height, Color color, long sequence) =>
        mailbox.Offer(width, height, width * 4, Solid(width, height, color), sequence).Should().BeTrue();

    // The wake is posted to the dispatcher, then presented on the next animation frame.
    private static void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static FramePixels Capture(Window window)
    {
        var frame = window.CaptureRenderedFrame();
        frame.Should().NotBeNull();
        return FramePixels.From(frame!);
    }

    [AvaloniaFact]
    public void AFrameOfANewSizeReplacesTheBitmap()
    {
        var (window, surface, mailbox) = Open();

        Offer(mailbox, 4, 8, Colors.Red, 1);
        Pump();
        surface.PresentedSize.Should().Be(new PixelSize(4, 8));
        var portrait = Capture(window);
        portrait.ColorAt(WindowSize / 2, WindowSize / 2).Should().Be(Colors.Red);
        portrait.ColorAt(5, WindowSize / 2).Should().Be(Colors.Black, "a portrait frame in a square is pillarboxed");

        Offer(mailbox, 8, 4, Colors.Blue, 2);
        Pump();
        surface.PresentedSize.Should().Be(new PixelSize(8, 4));
        var landscape = Capture(window);
        landscape.ColorAt(WindowSize / 2, WindowSize / 2).Should().Be(Colors.Blue);
        landscape.ColorAt(WindowSize / 2, 5).Should().Be(Colors.Black, "a landscape frame in a square is letterboxed");
        landscape.ColorAt(5, WindowSize / 2).Should().Be(Colors.Blue, "the new frame fills the width the old one did not");

        window.Close();
    }

    [AvaloniaFact]
    public void ClearLeavesNothingDrawn()
    {
        var (window, surface, mailbox) = Open();
        Offer(mailbox, 4, 4, Colors.Red, 1);
        Pump();
        Capture(window).ColorAt(WindowSize / 2, WindowSize / 2).Should().Be(Colors.Red, "or the check below proves nothing");

        surface.Clear();
        Pump();

        surface.PresentedSize.Should().BeNull();
        Capture(window).ColorAt(WindowSize / 2, WindowSize / 2).Should().Be(Colors.Black);
        window.Close();
    }

    [AvaloniaFact]
    public void AFrameOfferedDuringClearIsNotDrawn()
    {
        var (window, surface, mailbox) = Open();

        // The wake is already posted when the session ends; it must find nothing to show.
        Offer(mailbox, 4, 4, Colors.Red, 1);
        surface.Clear();
        Pump();

        surface.PresentedSize.Should().BeNull();
        Capture(window).ColorAt(WindowSize / 2, WindowSize / 2).Should().Be(Colors.Black);

        // The surface still works for the next session.
        Offer(mailbox, 4, 4, Colors.Lime, 2);
        Pump();
        Capture(window).ColorAt(WindowSize / 2, WindowSize / 2).Should().Be(Colors.Lime);
        window.Close();
    }
}
