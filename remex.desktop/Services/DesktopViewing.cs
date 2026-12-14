using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Remex.Core.Models;

namespace Remex.Desktop.Services;

/// <summary>What the tray icon shows about this screen (RemEx-xxz5f).</summary>
public enum TrayIndicator
{
    /// <summary>Nobody is looking.</summary>
    Idle,

    /// <summary>A phone is glancing at the screen through a live peek: a quiet dot.</summary>
    Peeking,

    /// <summary>A phone is streaming the screen: the full viewing icon.</summary>
    Viewing,
}

/// <summary>
/// The rules behind the PC's "a phone is viewing this screen" indicator, kept pure so they can be
/// tested without a window (RemEx-vvzv5). <c>DesktopViewerMonitor</c> and <c>WatchingPillPresenter</c>
/// apply them.
/// </summary>
public static class DesktopViewing
{
    /// <summary>The localization key for the tray's peeking line (RemEx-xxz5f).</summary>
    public const string PeekingKey = "Watching_TrayPeeking";

    /// <summary>A real stream always wins over a peek; the dot is only for a peek on its own.</summary>
    public static TrayIndicator ChooseTrayIndicator(bool anyoneViewing, bool anyonePeeking) =>
        anyoneViewing ? TrayIndicator.Viewing
        : anyonePeeking ? TrayIndicator.Peeking
        : TrayIndicator.Idle;

    /// <summary>The tray icon asset for <paramref name="indicator"/>.</summary>
    public static string TrayIconUri(TrayIndicator indicator) => indicator switch
    {
        TrayIndicator.Viewing => "avares://Remex.Desktop/Assets/icon-viewing.png",
        TrayIndicator.Peeking => "avares://Remex.Desktop/Assets/icon-peeking.png",
        _ => "avares://Remex.Desktop/Assets/icon.png",
    };

    /// <summary>
    /// The localization key and its argument for the line every surface shows, or null when nobody is
    /// viewing.
    /// </summary>
    public static (string Key, string? Argument)? Describe(IReadOnlyList<DesktopViewer> viewers)
    {
        ArgumentNullException.ThrowIfNull(viewers);
        return viewers.Count switch
        {
            0 => null,
            1 when !string.IsNullOrWhiteSpace(viewers[0].DeviceName) => ("Watching_PillSingle", viewers[0].DeviceName!.Trim()),
            1 => ("Watching_PillUnnamed", null),
            _ => ("Watching_PillMultiple", viewers.Count.ToString(System.Globalization.CultureInfo.CurrentCulture)),
        };
    }

    /// <summary>
    /// The displays that get a pill. Empty in tray-only mode or where the platform cannot show one; the
    /// tray carries the state alone then, and it can be quieter but never off.
    /// </summary>
    public static IReadOnlyList<DesktopDisplayInfo> DisplaysToShow(
        IReadOnlyList<DesktopViewer> viewers, bool trayOnly, bool platformSupportsPill)
    {
        ArgumentNullException.ThrowIfNull(viewers);
        if (trayOnly || !platformSupportsPill) return [];

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<DesktopDisplayInfo>();
        foreach (var display in viewers.SelectMany(v => v.Displays))
        {
            if (seen.Add(DisplayKey(display))) result.Add(display);
        }
        return result;
    }

    /// <summary>
    /// The watching-border windows that should exist (RemEx-ntn1d): one per display in
    /// <paramref name="displays"/>, none while a full-screen app is in front. Keyed by display, so a display
    /// that stops being streamed drops exactly its own.
    /// </summary>
    /// <param name="displays">From <see cref="DisplaysToShow"/>, so tray-only and the platform gate apply as they do to the pill.</param>
    /// <param name="hiddenForFullScreen">A full-screen app, game or presentation is in front.</param>
    public static IReadOnlyDictionary<string, DesktopDisplayInfo> BorderDisplays(
        IReadOnlyList<DesktopDisplayInfo> displays, bool hiddenForFullScreen)
    {
        ArgumentNullException.ThrowIfNull(displays);
        var result = new Dictionary<string, DesktopDisplayInfo>(StringComparer.Ordinal);
        if (hiddenForFullScreen) return result;

        foreach (var display in displays)
            result[DisplayKey(display)] = display;
        return result;
    }

    /// <summary>
    /// Which Avalonia screen shows <paramref name="display"/>: the one with identical bounds, else the
    /// one containing the display's centre (mixed-DPI layouts can disagree on exact bounds), else the
    /// primary.
    /// </summary>
    public static int MatchScreen(DesktopDisplayInfo display, IReadOnlyList<PixelRect> screens, int primaryIndex)
    {
        ArgumentNullException.ThrowIfNull(display);
        ArgumentNullException.ThrowIfNull(screens);

        var bounds = new PixelRect(display.Left, display.Top, display.Width, display.Height);
        for (var i = 0; i < screens.Count; i++)
        {
            if (screens[i] == bounds) return i;
        }

        var centre = new PixelPoint(display.Left + (display.Width / 2), display.Top + (display.Height / 2));
        for (var i = 0; i < screens.Count; i++)
        {
            if (screens[i].Contains(centre)) return i;
        }

        return primaryIndex;
    }

    /// <summary>
    /// Value comparison of two snapshots. <see cref="DesktopViewer"/>'s record equality compares its
    /// display list by reference, so it cannot be used for this.
    /// </summary>
    public static bool SameViewers(IReadOnlyList<DesktopViewer> a, IReadOnlyList<DesktopViewer> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            var x = a[i];
            var y = b[i];
            if (!string.Equals(x.ClientId, y.ClientId, StringComparison.Ordinal)
                || !string.Equals(x.DeviceName, y.DeviceName, StringComparison.Ordinal)
                || x.CaptureMode != y.CaptureMode
                || !x.Displays.SequenceEqual(y.Displays))
                return false;
        }
        return true;
    }

    /// <summary>Identity of a display for de-duplication: its id, or its bounds when it has none.</summary>
    internal static string DisplayKey(DesktopDisplayInfo display) =>
        string.IsNullOrEmpty(display.DisplayId)
            ? FormattableString.Invariant($"{display.Left},{display.Top},{display.Width},{display.Height}")
            : display.DisplayId;
}
