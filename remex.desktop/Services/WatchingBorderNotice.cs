namespace Remex.Desktop.Services;

/// <summary>
/// The one-time "new: a border while your screen is viewed" notice (RemEx-ntn1d): shown the first time a
/// border is ever shown on this PC, and never again. <see cref="WatchingPillPresenter"/> applies it.
/// </summary>
public static class WatchingBorderNotice
{
    /// <summary>Localization key of the notice's title.</summary>
    public const string TitleKey = "Watching_BorderNoticeTitle";

    /// <summary>Localization key of the notice's body.</summary>
    public const string BodyKey = "Watching_BorderNoticeBody";

    /// <summary>
    /// Whether to announce now. Only when a border has just been shown (so never in tray-only, on Linux or
    /// over a full-screen app), and only if it has never reached the user, on disk or earlier this run.
    /// </summary>
    /// <param name="shownOnDisk"><c>DashboardProfile.WatchingBorderNoticeShown</c>.</param>
    /// <param name="shownThisRun">Already delivered this run; covers a save the layout service did not write.</param>
    /// <param name="borderJustShown">A border window was opened in this reconcile.</param>
    public static bool ShouldShow(bool shownOnDisk, bool shownThisRun, bool borderJustShown) =>
        borderJustShown && !shownOnDisk && !shownThisRun;

    /// <summary>
    /// Whether the notice counts as shown. Only a toast or a balloon does: a suppressed or failed one is tried
    /// again the next time a border appears.
    /// </summary>
    public static bool ShouldRecord(NotificationDelivery delivery) =>
        delivery is NotificationDelivery.InApp or NotificationDelivery.TrayBalloon;
}
