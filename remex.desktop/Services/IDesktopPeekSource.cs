using System;

namespace Remex.Desktop.Services;

/// <summary>
/// Whether a paired phone is glancing at this PC's screen through a live peek (RemEx-xxz5f), so the
/// tray can show a quiet dot. Implemented by the host's <c>DesktopPeekService</c>, which the desktop
/// cannot name, for the same reason as <see cref="IDesktopViewerSource"/>.
/// </summary>
public interface IDesktopPeekSource
{
    /// <summary>True from an answered peek until a few seconds after the last one.</summary>
    bool IsPeeking { get; }

    /// <summary>
    /// Raised on the host's thread, outside any lock, when <see cref="IsPeeking"/> changed. Marshal to
    /// the UI thread and re-read; never block the caller.
    /// </summary>
    event Action? Changed;
}
