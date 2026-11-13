using FluentAssertions;
using Remex.Core.Models;
using Remex.Desktop.Services;
using Remex.Desktop.ViewModels;

namespace Remex.Desktop.Tests.ViewModels;

/// <summary>
/// <see cref="DesktopViewerMonitor"/> against a fake <see cref="IDesktopViewerSource"/> (RemEx-vvzv5):
/// every surface reads the monitor, so it has to follow the host and stop every viewer it lists.
/// </summary>
/// <remarks>
/// The monitor is a process-wide singleton that attaches once and keeps the source it resolved, so
/// <see cref="Harness"/> attaches it to one fake for the whole test process, through the same
/// <c>App.EmbeddedHostServices</c> seam the other locator tests swap. Each test leaves the fake empty.
/// </remarks>
public sealed class DesktopViewerMonitorTests : IDisposable
{
    private static readonly DesktopDisplayInfo Primary = new()
    {
        DisplayId = "D1", IsPrimary = true, Left = 0, Top = 0, Width = 1920, Height = 1080,
    };

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly DesktopViewerMonitor _monitor = Harness.Attach();
    private readonly FakeViewerSource _source = Harness.Source;

    public void Dispose()
    {
        _source.Reset();
        _monitor.Refresh();
    }

    private static DesktopViewer Viewer(string clientId, string? name) =>
        new(clientId, name, DesktopCaptureMode.Monitor, [Primary]);

    [Fact]
    public void AttachSubscribesToTheSource()
    {
        _source.SubscriberCount.Should().BeGreaterThan(0, "a monitor that never hears Changed freezes every surface");
    }

    [Fact]
    public void ViewersAndTheLineFollowTheSource()
    {
        _source.Viewers = [Viewer("phone-a", "Pixel 9")];
        _monitor.Refresh();

        _monitor.Viewers.Select(v => v.ClientId).Should().Equal("phone-a");
        _monitor.IsAnyoneViewing.Should().BeTrue();
        _monitor.ViewingText.Should().Contain("Pixel 9");

        _source.Viewers = [Viewer("phone-a", "Pixel 9"), Viewer("phone-b", "Galaxy")];
        _monitor.Refresh();

        _monitor.Viewers.Should().HaveCount(2);
        _monitor.ViewingText.Should().Contain("2").And.NotContain("Pixel 9");

        _source.Viewers = [];
        _monitor.Refresh();

        _monitor.Viewers.Should().BeEmpty();
        _monitor.IsAnyoneViewing.Should().BeFalse();
        _monitor.ViewingText.Should().BeEmpty("nobody viewing means nothing to say");
    }

    [Fact]
    public void AnIdenticalSnapshotDoesNotRepublishViewers()
    {
        _source.Viewers = [Viewer("phone-a", "Pixel 9")];
        _monitor.Refresh();
        var raised = 0;
        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(DesktopViewerMonitor.Viewers)) raised++;
        }

        _monitor.PropertyChanged += OnChanged;
        try
        {
            // A fresh list with the same contents: record equality alone would call it different.
            _source.Viewers = [Viewer("phone-a", "Pixel 9")];
            _monitor.Refresh();
        }
        finally
        {
            _monitor.PropertyChanged -= OnChanged;
        }

        raised.Should().Be(0, "every Viewers change re-plans the pill windows");
    }

    [Fact]
    public async Task StopAllStopsEachViewerOnceAndAnnouncesTheStopFirst()
    {
        _source.Viewers = [Viewer("phone-a", "Pixel 9"), Viewer("phone-b", "Galaxy")];
        _monitor.Refresh();
        var stopsWhenAnnounced = -1;
        void OnStop() => stopsWhenAnnounced = _source.Stopped.Count;

        _monitor.StopRequested += OnStop;
        try
        {
            await _monitor.StopAllAsync().WaitAsync(Timeout);
        }
        finally
        {
            _monitor.StopRequested -= OnStop;
        }

        _source.Stopped.Should().Equal("phone-a", "phone-b");
        stopsWhenAnnounced.Should().Be(0, "the pill hides on StopRequested, before the streams are cancelled");
    }

    [Fact]
    public async Task AFailedStopStillStopsTheRest()
    {
        _source.Viewers = [Viewer("phone-a", "Pixel 9"), Viewer("phone-b", "Galaxy")];
        _source.ThrowFor = "phone-a";
        _monitor.Refresh();

        await _monitor.StopAllAsync().WaitAsync(Timeout);

        _source.Stopped.Should().Equal("phone-a", "phone-b");
    }

    [Fact]
    public async Task StopAllWithNobodyViewingDoesNothing()
    {
        _monitor.Refresh();
        var announced = false;
        void OnStop() => announced = true;

        _monitor.StopRequested += OnStop;
        try
        {
            await _monitor.StopAllAsync().WaitAsync(Timeout);
        }
        finally
        {
            _monitor.StopRequested -= OnStop;
        }

        _source.Stopped.Should().BeEmpty();
        announced.Should().BeFalse();
    }

    private static class Harness
    {
        public static readonly FakeViewerSource Source = new();
        private static bool s_attached;

        public static DesktopViewerMonitor Attach()
        {
            if (!s_attached)
            {
                s_attached = true;
                var saved = App.EmbeddedHostServices;
                App.EmbeddedHostServices = new SingleService(Source);
                try
                {
                    DesktopViewerMonitor.Instance.Attach();
                }
                finally
                {
                    App.EmbeddedHostServices = saved;
                }
            }

            return DesktopViewerMonitor.Instance;
        }
    }

    private sealed class SingleService(IDesktopViewerSource source) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IDesktopViewerSource) ? source : null;
    }

    private sealed class FakeViewerSource : IDesktopViewerSource
    {
        private Action? _changed;

        public IReadOnlyList<DesktopViewer> Viewers { get; set; } = [];

        public List<string> Stopped { get; } = new();

        public string? ThrowFor { get; set; }

        public int SubscriberCount { get; private set; }

        public event Action? Changed
        {
            add { _changed += value; SubscriberCount++; }
            remove { _changed -= value; SubscriberCount--; }
        }

        public IReadOnlyList<DesktopViewer> Snapshot() => Viewers;

        public Task<bool> StopViewerAsync(string clientId)
        {
            Stopped.Add(clientId);
            if (clientId == ThrowFor) throw new InvalidOperationException("stop failed");
            return Task.FromResult(true);
        }

        public void Reset()
        {
            Viewers = [];
            Stopped.Clear();
            ThrowFor = null;
        }
    }
}
