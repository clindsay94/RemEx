using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Remex.Core.Models;

namespace Remex.Desktop.Services;

/// <summary>
/// One paired phone that is streaming this PC's screen right now.
/// </summary>
/// <remarks>
/// <see cref="Displays"/> is a list, so record equality compares it by reference. Compare snapshots
/// by value explicitly (<see cref="DesktopViewing.SameViewers"/>).
/// </remarks>
public sealed record DesktopViewer(
    string ClientId,
    string? DeviceName,
    DesktopCaptureMode CaptureMode,
    IReadOnlyList<DesktopDisplayInfo> Displays);

/// <summary>
/// The phones streaming this PC's screen over <c>/ws/desktop</c>, as the desktop UI can see them
/// (RemEx-vvzv5).
/// </summary>
/// <remarks>
/// Declared here for the same dependency-direction reason as <see cref="IClientSessionSource"/>: the one
/// implementation is the host's <c>DesktopSessionRegistry</c>, which the desktop cannot name. A viewer
/// appears only once its <c>desktop_start</c> has been answered, never at take-over, so an
/// unauthenticated attempt never shows up here. Loopback streams are never reported.
/// </remarks>
public interface IDesktopViewerSource
{
    /// <summary>Every viewer right now. Never null; empty when none.</summary>
    IReadOnlyList<DesktopViewer> Snapshot();

    /// <summary>
    /// Raised on the host's thread, outside any lock, when <see cref="Snapshot"/> changed. Marshal to
    /// the UI thread and re-read; never block the caller.
    /// </summary>
    event Action? Changed;

    /// <summary>
    /// Cancels that phone's stream. The viewer leaves <see cref="Snapshot"/> when the stream drains,
    /// not here. The pairing and the <c>/ws</c> session are untouched. False for a blank id or when
    /// there was no stream to cancel.
    /// </summary>
    Task<bool> StopViewerAsync(string clientId);
}
