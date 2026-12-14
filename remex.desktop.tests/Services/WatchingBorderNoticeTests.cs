using System.IO;
using System.Text.Json;
using FluentAssertions;
using Remex.Core.Models;
using Remex.Desktop.Services;

namespace Remex.Desktop.Tests.Services;

/// <summary>
/// The one-time border notice (RemEx-ntn1d): shown the first time a border appears, recorded only once it
/// reached a toast or balloon, and never shown again, across restarts too.
/// </summary>
public sealed class WatchingBorderNoticeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("remex-border-notice-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { /* best effort */ }
    }

    [Fact]
    public void ItShowsOnlyWhenABorderHasJustAppeared_AndOnlyIfItNeverWasShownBefore()
    {
        WatchingBorderNotice.ShouldShow(shownOnDisk: false, shownThisRun: false, borderJustShown: true).Should().BeTrue();
        WatchingBorderNotice.ShouldShow(false, false, borderJustShown: false).Should().BeFalse("tray-only, Linux and full screen show no border");
        WatchingBorderNotice.ShouldShow(shownOnDisk: true, false, true).Should().BeFalse();
        WatchingBorderNotice.ShouldShow(false, shownThisRun: true, true).Should().BeFalse("a save the layout service skipped must not repeat it");
    }

    [Theory]
    [InlineData(NotificationDelivery.InApp, true)]
    [InlineData(NotificationDelivery.TrayBalloon, true)]
    [InlineData(NotificationDelivery.Suppressed, false)]
    [InlineData(NotificationDelivery.Failed, false)]
    public void ItCountsAsShownOnlyOnceAToastOrBalloonTookIt(NotificationDelivery delivery, bool records)
    {
        WatchingBorderNotice.ShouldRecord(delivery).Should().Be(records);
    }

    [Fact]
    public void AcrossManyBordersAndARestart_ItIsAnnouncedExactlyOnce()
    {
        var path = Path.Combine(_dir, "dashboard_layout.json");
        var profile = new DashboardProfile();
        var announced = 0;

        // A failed first try, then a success, then more borders, then a restart, then more borders.
        var deliveries = new Queue<NotificationDelivery>([NotificationDelivery.Failed, NotificationDelivery.TrayBalloon]);
        for (var run = 0; run < 2; run++)
        {
            var shownThisRun = false;
            for (var border = 0; border < 4; border++)
            {
                if (!WatchingBorderNotice.ShouldShow(profile.WatchingBorderNoticeShown, shownThisRun, borderJustShown: true))
                    continue;
                var delivery = deliveries.Count > 0 ? deliveries.Dequeue() : NotificationDelivery.InApp;
                if (!WatchingBorderNotice.ShouldRecord(delivery)) continue;
                announced++;
                shownThisRun = true;
                profile = profile with { WatchingBorderNoticeShown = true };
            }

            File.WriteAllText(path, JsonSerializer.Serialize(profile, DashboardLayoutService.JsonOptions));
            profile = DashboardLayoutService.ReadAndMigrate(path, out _)!;
        }

        announced.Should().Be(1);
        profile.WatchingBorderNoticeShown.Should().BeTrue();
    }

    [Fact]
    public void AnOldProfileHasNeverShownIt_AndTheFlagRoundTrips()
    {
        var path = Path.Combine(_dir, "dashboard_layout.json");
        File.WriteAllText(path, "{\"closeToTray\":true}");
        DashboardLayoutService.ReadAndMigrate(path, out _)!.WatchingBorderNoticeShown.Should().BeFalse();

        File.WriteAllText(path, JsonSerializer.Serialize(
            new DashboardProfile { WatchingBorderNoticeShown = true }, DashboardLayoutService.JsonOptions));
        DashboardLayoutService.ReadAndMigrate(path, out _)!.WatchingBorderNoticeShown.Should().BeTrue();
    }
}
