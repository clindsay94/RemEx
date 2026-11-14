namespace Remex.Core.Models;

/// <summary>
/// A phone asking for one small still of the PC screen, sent as <c>desktop_peek_request</c>
/// (RemEx-xxz5f).
/// </summary>
/// <remarks>
/// Answered from the screenshot path, never the stream pipeline, so a peek cannot compete with or
/// evict a real <c>/ws/desktop</c> session. Pull-only: a phone that is not showing the picture never
/// receives one.
/// </remarks>
public sealed record DesktopPeekRequest
{
    /// <summary>
    /// Widest image the phone wants, in pixels, from <c>DesktopPeekValidation.MinWidth</c> to
    /// <c>DesktopPeekValidation.MaxWidth</c>.
    /// </summary>
    public int MaxWidth { get; init; }
}
