using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Remex.Agent.Services.RemoteDesktop;
using Remex.Agent.Services.Routines;
using Remex.Agent.Services.Screenshot;
using Remex.Core.Messages;
using Remex.Core.Models;
using Remex.Core.Services;
using Remex.Core.Validation;
using SkiaSharp;

namespace Remex.Agent.Tests;

/// <summary>
/// Live peek (RemEx-xxz5f): one small JPEG from the screenshot path, rate-limited per phone, and no
/// capture at all while held, locked, display-off or streaming.
/// </summary>
public sealed class DesktopPeekServiceTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);

    private sealed class FakeCapture(int width, int height) : IScreenCaptureService
    {
        public int RawCaptures;
        public bool DisplayOff { get; set; }
        public bool Stale { get; set; }

        public bool IsDisplayPoweredOff => DisplayOff;

        public Task<ReadOnlyMemory<byte>> CaptureScreenAsync(int quality = 50, double scale = 1.0, bool drawCursor = true, CancellationToken ct = default)
            => throw new InvalidOperationException("A peek must use the raw screenshot path, not the stream's JPEG path.");

        public Task<ScreenCaptureResult> CaptureRawScreenLiveAsync(double scale = 1.0, bool drawCursor = true, CancellationToken ct = default)
        {
            Interlocked.Increment(ref RawCaptures);
            var w = CaptureScaling.ScaledEven(width, scale);
            var h = CaptureScaling.ScaledEven(height, scale);
            var pixels = new byte[w * h * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 0x40;
                pixels[i + 1] = 0x80;
                pixels[i + 2] = 0xC0;
                pixels[i + 3] = 0xFF;
            }

            return Task.FromResult(new ScreenCaptureResult(pixels, isLive: !Stale));
        }

        public (int Width, int Height, int Left, int Top) GetScreenSize() => (width, height, 0, 0);
    }

    private sealed class FakeLock : ISessionLockProbe
    {
        public bool Locked { get; set; }

        public bool IsLocked() => Locked;
    }

    private sealed class Rig
    {
        public required FakeTimeProvider Time { get; init; }
        public required FakeCapture Capture { get; init; }
        public required FakeLock Lock { get; init; }
        public required DesktopSessionRegistry Sessions { get; init; }
        public required DesktopPeekService Peek { get; init; }
        public List<RemexMessage> Replies { get; } = [];

        public async Task AskAsync(string clientId = "phone-a", int maxWidth = DesktopPeekValidation.MaxWidth, string? correlationId = "c-1")
        {
            var task = Peek.HandleAsync(
                clientId,
                new DesktopPeekRequest { MaxWidth = maxWidth },
                correlationId,
                reply =>
                {
                    lock (Replies) Replies.Add(reply);
                    return Task.CompletedTask;
                },
                CancellationToken.None);
            Assert.Same(task, await Task.WhenAny(task, Task.Delay(Budget)));
            await task;
        }
    }

    private static Rig Make(int width = 1920, int height = 1080)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero));
        var capture = new FakeCapture(width, height);
        var lockProbe = new FakeLock();
        var sessions = new DesktopSessionRegistry(NullLogger<DesktopSessionRegistry>.Instance, time);
        var screenshots = new ScreenshotService(capture, () => Path.GetTempPath(), () => time.GetUtcNow());
        var peek = new DesktopPeekService(
            screenshots, capture, lockProbe, sessions, NullLogger<DesktopPeekService>.Instance, time);
        return new Rig { Time = time, Capture = capture, Lock = lockProbe, Sessions = sessions, Peek = peek };
    }

    [Theory]
    [InlineData(1920, 1080, 480)]
    [InlineData(3840, 2160, 480)]
    [InlineData(1365, 768, 320)]
    [InlineData(640, 480, 480)]
    public async Task Ok_IsAnOpaqueJpegNoWiderThanAsked(int screenWidth, int screenHeight, int maxWidth)
    {
        var rig = Make(screenWidth, screenHeight);

        await rig.AskAsync(maxWidth: maxWidth, correlationId: "peek-7");

        var reply = Assert.Single(rig.Replies);
        Assert.Equal(MessageTypes.DesktopPeekResponse, reply.Type);
        Assert.Equal("peek-7", reply.CorrelationId);
        var peek = Assert.IsType<DesktopPeekResponse>(reply.DesktopPeekResponse);
        Assert.Equal(DesktopPeekValidation.StateOk, peek.State);

        var jpeg = Convert.FromBase64String(Assert.IsType<string>(peek.JpegBase64));
        Assert.True(jpeg.Length <= DesktopPeekValidation.MaxJpegBytes);
        Assert.Equal(0xFF, jpeg[0]);
        Assert.Equal(0xD8, jpeg[1]);

        using var decoded = SKBitmap.Decode(jpeg);
        Assert.NotNull(decoded);
        Assert.Equal(peek.Width, decoded.Width);
        Assert.Equal(peek.Height, decoded.Height);
        Assert.InRange(peek.Width, 1, maxWidth);
        Assert.True(peek.Width <= DesktopPeekValidation.MaxWidth);
        Assert.Empty(rig.Sessions.Snapshot());
    }

    // Defect: drop the TryAdmit check in HandleAsync.
    [Fact]
    public async Task ASecondRequestInsideOneSecond_GetsNoReply()
    {
        var rig = Make();

        await rig.AskAsync();
        rig.Time.Advance(TimeSpan.FromMilliseconds(999));
        await rig.AskAsync();

        Assert.Single(rig.Replies);
        Assert.Equal(1, rig.Capture.RawCaptures);

        rig.Time.Advance(TimeSpan.FromMilliseconds(1));
        await rig.AskAsync();
        Assert.Equal(2, rig.Replies.Count);
    }

    [Fact]
    public async Task TheRateLimitIsPerPhone()
    {
        var rig = Make();

        await rig.AskAsync("phone-a");
        await rig.AskAsync("phone-b");

        Assert.Equal(2, rig.Replies.Count);
    }

    // Defect: drop the RefusesPeek check in AnswerAsync, or the _peekPauses write in StopViewerAsync.
    [Fact]
    public async Task AfterAnInBandStop_IsHeld_WithNoCapture()
    {
        var rig = Make();
        await DesktopPeekPauseTests.StopCapableStreamInBandAsync(rig.Sessions, "phone-a");
        Assert.False(rig.Sessions.RefusesStream("phone-a", isLoopback: false));
        Assert.Empty(rig.Sessions.Snapshot());

        await rig.AskAsync();

        Assert.Equal(DesktopPeekValidation.StateHeld, Assert.Single(rig.Replies).DesktopPeekResponse!.State);
        Assert.Null(rig.Replies[0].DesktopPeekResponse!.JpegBase64);
        Assert.Equal(0, rig.Capture.RawCaptures);
    }

    [Fact]
    public async Task Locked_IsLocked_WithNoCapture()
    {
        var rig = Make();
        rig.Lock.Locked = true;

        await rig.AskAsync();

        Assert.Equal(DesktopPeekValidation.StateLocked, Assert.Single(rig.Replies).DesktopPeekResponse!.State);
        Assert.Equal(0, rig.Capture.RawCaptures);
    }

    [Fact]
    public async Task DisplayOff_IsUnavailable_WithNoCapture()
    {
        var rig = Make();
        rig.Capture.DisplayOff = true;

        await rig.AskAsync();

        Assert.Equal(DesktopPeekValidation.StateUnavailable, Assert.Single(rig.Replies).DesktopPeekResponse!.State);
        Assert.Equal(0, rig.Capture.RawCaptures);
    }

    // Defect: drop the Snapshot().Count check in AnswerAsync.
    [Fact]
    public async Task AnyLiveStream_IsBusy_WithNoCapture()
    {
        var rig = Make();
        using var stream = await rig.Sessions.TakeOverAsync("phone-b", TimeSpan.FromMilliseconds(100), CancellationToken.None);
        rig.Sessions.ReportViewing(stream, "phone-b", "Pixel", DesktopCaptureMode.VirtualDesktop, []);

        await rig.AskAsync("phone-a");

        Assert.Equal(DesktopPeekValidation.StateBusy, Assert.Single(rig.Replies).DesktopPeekResponse!.State);
        Assert.Equal(0, rig.Capture.RawCaptures);
        Assert.Single(rig.Sessions.Snapshot());
    }

    [Fact]
    public async Task AStaleFrame_IsUnavailable()
    {
        var rig = Make();
        rig.Capture.Stale = true;

        await rig.AskAsync();

        Assert.Equal(DesktopPeekValidation.StateUnavailable, Assert.Single(rig.Replies).DesktopPeekResponse!.State);
        Assert.False(rig.Peek.IsPeeking);
    }

    [Fact]
    public async Task AnInvalidWidth_GetsNoReply()
    {
        var rig = Make();

        await rig.AskAsync(maxWidth: DesktopPeekValidation.MaxWidth + 1);

        Assert.Empty(rig.Replies);
        Assert.Equal(0, rig.Capture.RawCaptures);
    }

    // Defect: drop the timer Change in MarkPeeked AND the extension check in OnLingerElapsed.
    [Fact]
    public async Task IsPeeking_ClearsFiveSecondsAfterTheLastOk()
    {
        var rig = Make();
        var changes = 0;
        rig.Peek.Changed += () => Interlocked.Increment(ref changes);

        Assert.False(rig.Peek.IsPeeking);
        await rig.AskAsync();
        Assert.True(rig.Peek.IsPeeking);

        rig.Time.Advance(TimeSpan.FromSeconds(2));
        await rig.AskAsync();
        rig.Time.Advance(TimeSpan.FromSeconds(4));
        Assert.True(rig.Peek.IsPeeking);

        rig.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.False(rig.Peek.IsPeeking);
        Assert.Equal(2, changes);
        Assert.Empty(rig.Sessions.Snapshot());
    }

    [Fact]
    public async Task ARefusedPeek_DoesNotLightTheTray()
    {
        var rig = Make();
        rig.Lock.Locked = true;

        await rig.AskAsync();

        Assert.False(rig.Peek.IsPeeking);
    }
}
