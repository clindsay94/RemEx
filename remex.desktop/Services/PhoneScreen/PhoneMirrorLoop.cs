namespace Remex.Desktop.Services.PhoneScreen;

/// <summary>
/// A phone viewing this PC while the PC shows that same phone's screen would mirror itself endlessly, so the
/// phone window refuses to show it.
/// </summary>
public static class PhoneMirrorLoop
{
    /// <summary>True when the phone in the session is one of the PC's current viewers (ordinal client id match).</summary>
    public static bool IsLoop(string? sessionClientId, IReadOnlyList<DesktopViewer> viewers)
    {
        ArgumentNullException.ThrowIfNull(viewers);

        if (string.IsNullOrEmpty(sessionClientId))
            return false;

        foreach (var viewer in viewers)
        {
            if (string.Equals(viewer.ClientId, sessionClientId, StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}
