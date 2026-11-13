using Remex.Core.Models;

namespace Remex.Agent.Services.RemoteDesktop;

/// <summary>Which displays a stream's capture target covers, for the watching indicator (RemEx-vvzv5).</summary>
public static class DesktopViewerDisplays
{
    /// <summary>
    /// A monitor target with a known id gives that display. The whole desktop, no target, or an id the
    /// catalog no longer has gives every display: the stream is then showing more than one screen, or
    /// the host fell back to the whole desktop, and the pill must not under-report.
    /// </summary>
    /// <remarks>
    /// Pass the target from <see cref="DesktopSessionRegistry.ResolveReportedTarget"/>, not the raw report:
    /// a start that names no target leaves capture where it was, so null here means "never set".
    /// </remarks>
    public static (DesktopCaptureMode CaptureMode, IReadOnlyList<DesktopDisplayInfo> Displays) Resolve(
        DesktopCaptureTarget? target, DesktopDisplayCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        if (target is { CaptureMode: DesktopCaptureMode.Monitor, DisplayId: { Length: > 0 } displayId })
        {
            foreach (var display in catalog.Displays)
            {
                if (string.Equals(display.DisplayId, displayId, StringComparison.Ordinal))
                    return (DesktopCaptureMode.Monitor, [display]);
            }
        }

        return (DesktopCaptureMode.VirtualDesktop, catalog.Displays.ToArray());
    }
}
