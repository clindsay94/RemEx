using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Remex.Core.Logging;
using Remex.Desktop.Services;

namespace Remex.Desktop.ViewModels;

/// <summary>
/// Which paired phones are streaming this PC's screen, as every surface should say it (RemEx-vvzv5):
/// the pill, the tray icon, tooltip, menu and flyout.
/// </summary>
/// <remarks>
/// <para>
/// PUSHED, NOT POLLED, unlike <see cref="PhonePresenceMonitor"/>: the host raises
/// <see cref="IDesktopViewerSource.Changed"/> on every edge, including a guaranteed end edge when the
/// stream drains, so a poll would only leave a stream unannounced for up to one interval.
/// </para>
/// <para>
/// A PROCESS-WIDE SINGLETON AND NOT DISPOSABLE, for <see cref="PhonePresenceMonitor"/>'s reasons: a
/// tear-down on a shared singleton is a kill switch that silently freezes every surface.
/// </para>
/// </remarks>
public sealed partial class DesktopViewerMonitor : ObservableObject
{
    /// <summary>The one instance every surface reads.</summary>
    public static DesktopViewerMonitor Instance { get; } = new();

    /// <summary>The phones viewing right now. Never null.</summary>
    [ObservableProperty]
    private IReadOnlyList<DesktopViewer> _viewers = [];

    /// <summary>Whether any phone is viewing.</summary>
    [ObservableProperty]
    private bool _isAnyoneViewing;

    /// <summary>The localized "… is viewing this screen" line; empty when nobody is.</summary>
    [ObservableProperty]
    private string _viewingText = string.Empty;

    /// <summary>Whether a phone is glancing at the screen through a live peek (RemEx-xxz5f).</summary>
    [ObservableProperty]
    private bool _isAnyonePeeking;

    /// <summary>The localized peeking line; empty when nobody is peeking.</summary>
    [ObservableProperty]
    private string _peekingText = string.Empty;

    private IDesktopViewerSource? _source;
    private IDesktopPeekSource? _peekSource;
    private bool _attached;

    /// <summary>
    /// Raised on the UI thread when the user asks to stop, before the streams are cancelled, so the
    /// pill can hide at once instead of waiting out its reconnect grace.
    /// </summary>
    public event Action? StopRequested;

    private DesktopViewerMonitor()
    {
        LocalizationService.Instance.PropertyChanged += OnLocalizationChanged;
    }

    /// <summary>
    /// Subscribes to the embedded host's viewer source, once for the process. Called from app init,
    /// after the host published its container; a host that failed to start leaves this off for the
    /// process, and it says so once.
    /// </summary>
    public void Attach()
    {
        if (_attached) return;
        _attached = true;

        _peekSource = EmbeddedHostServiceLocator.TryResolve<IDesktopPeekSource>();
        if (_peekSource is not null)
            _peekSource.Changed += () => Dispatcher.UIThread.Post(Refresh);

        _source = EmbeddedHostServiceLocator.TryResolve<IDesktopViewerSource>();
        if (_source is null)
        {
            InMemoryLogSink.Append(LogLevel.Warning, "Watching",
                "No desktop viewer source in this process, so screen viewing will not be shown", null);
            return;
        }

        // The host raises this on its own thread; never block it, just re-read on the UI thread.
        _source.Changed += () => Dispatcher.UIThread.Post(Refresh);
        Refresh();
    }

    /// <summary>Re-reads the host's viewers and republishes what every surface shows.</summary>
    public void Refresh()
    {
        var snapshot = _source?.Snapshot() ?? [];
        if (!DesktopViewing.SameViewers(Viewers, snapshot))
            Viewers = snapshot;

        IsAnyoneViewing = snapshot.Count > 0;
        ViewingText = FormatLine(DesktopViewing.Describe(snapshot));

        IsAnyonePeeking = _peekSource?.IsPeeking ?? false;
        PeekingText = IsAnyonePeeking ? LocalizationService.Instance[DesktopViewing.PeekingKey] : string.Empty;
    }

    /// <summary>Stops every phone viewing this screen. Pairings and control sessions are untouched.</summary>
    public async Task StopAllAsync()
    {
        var source = _source;
        var viewers = Viewers;
        if (source is null || viewers.Count == 0) return;

        StopRequested?.Invoke();
        foreach (var viewer in viewers)
        {
            try
            {
                await source.StopViewerAsync(viewer.ClientId);
            }
            catch (Exception ex)
            {
                InMemoryLogSink.Append(LogLevel.Warning, "Watching", "Stopping a screen viewer failed", ex);
            }
        }
    }

    internal static string FormatLine((string Key, string? Argument)? line)
    {
        if (line is not { } value) return string.Empty;
        var template = LocalizationService.Instance[value.Key];
        if (value.Argument is null) return template;
        try
        {
            return string.Format(CultureInfo.CurrentCulture, template, value.Argument);
        }
        catch (FormatException ex)
        {
            // A translation that lost its placeholder must not leave every surface blank.
            InMemoryLogSink.Append(LogLevel.Warning, "Watching", $"Bad format string for {value.Key}", ex);
            return template;
        }
    }

    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e)
    {
        ViewingText = FormatLine(DesktopViewing.Describe(Viewers));
        PeekingText = IsAnyonePeeking ? LocalizationService.Instance[DesktopViewing.PeekingKey] : string.Empty;
    }
}
