using System.IO;
using System.Text.Json;
using Moq;
using Remex.Core.Models;
using Remex.Core.Services;
using Remex.Desktop.Services;
using Remex.Desktop.Services.Backup;
using Remex.Desktop.Services.FileTransfer;
using Remex.Desktop.ViewModels;

namespace Remex.Desktop.Tests.Services;

/// <summary>
/// The "tray only" setting for the watching indicator (RemEx-vvzv5). An old profile has no such key
/// and must read as the full indicator; there is no setting that turns it off.
/// </summary>
public sealed class WatchingIndicatorProfileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("remex-watching-profile-").FullName;
    private DashboardLayoutService? _layoutService;

    public void Dispose()
    {
        _layoutService?.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { /* best effort */ }
    }

    private string ProfilePath => Path.Combine(_dir, "dashboard_layout.json");

    [Fact]
    public void AProfileWithoutTheKey_ReadsAsTheFullIndicator()
    {
        File.WriteAllText(ProfilePath, "{\"closeToTray\":true}");

        var profile = DashboardLayoutService.ReadAndMigrate(ProfilePath, out _);

        Assert.NotNull(profile);
        Assert.False(profile!.WatchingIndicatorTrayOnly);
        Assert.False(new DashboardProfile().WatchingIndicatorTrayOnly);
    }

    [Fact]
    public void TrayOnly_RoundTripsThroughTheRealReader()
    {
        var json = JsonSerializer.Serialize(
            new DashboardProfile() with { WatchingIndicatorTrayOnly = true }, DashboardLayoutService.JsonOptions);
        File.WriteAllText(ProfilePath, json);

        var profile = DashboardLayoutService.ReadAndMigrate(ProfilePath, out _);

        Assert.True(profile!.WatchingIndicatorTrayOnly);
    }

    // Defect: leave WatchingIndicatorTrayOnly out of the `with` in SettingsViewModel.Save.
    [Fact]
    public async Task TurningItOnInSettings_IsSavedToDisk()
    {
        _layoutService = new DashboardLayoutService(ProfilePath, new ThemeService { PostToUiThread = action => action() });
        await _layoutService.LoadAsync();
        var savefile = new RemexSavefileService(
            _layoutService, Mock.Of<ILauncherStorageService>(), new FileTransferRootSettingsService());
        var vm = new SettingsViewModel(
            _layoutService, new ConnectionViewModel(), null!, null!, savefile,
            new SensorAlertStore(), new SensorAlertTracker(), null!);

        vm.IsWatchingIndicatorTrayOnly = true;

        Assert.True(_layoutService.CurrentProfile!.WatchingIndicatorTrayOnly);
        var flush = _layoutService.FlushAsync();
        Assert.Same(flush, await Task.WhenAny(flush, Task.Delay(TimeSpan.FromSeconds(10))));
        await flush;
        Assert.True(DashboardLayoutService.ReadAndMigrate(ProfilePath, out _)!.WatchingIndicatorTrayOnly);
    }
}
