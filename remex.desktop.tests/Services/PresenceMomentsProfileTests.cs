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
/// The two live link settings (RemEx-d1od5): arrival moments on by default, the departure Lock toast
/// off by default. An old profile has neither key, and a save from any other view model keeps both.
/// </summary>
public sealed class PresenceMomentsProfileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("remex-presence-profile-").FullName;
    private DashboardLayoutService? _layoutService;

    public void Dispose()
    {
        _layoutService?.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { /* best effort */ }
    }

    private string ProfilePath => Path.Combine(_dir, "dashboard_layout.json");

    private static readonly DashboardProfile NonDefault =
        new DashboardProfile() with { ArrivalMomentsEnabled = false, DepartureLockToastEnabled = true };

    [Fact]
    public void AProfileWithoutEitherKey_ReadsArrivalOn_AndTheLockToastOff()
    {
        File.WriteAllText(ProfilePath, "{\"closeToTray\":true}");

        var profile = DashboardLayoutService.ReadAndMigrate(ProfilePath, out _);

        Assert.NotNull(profile);
        Assert.True(profile!.ArrivalMomentsEnabled);
        Assert.False(profile.DepartureLockToastEnabled);
        Assert.True(new DashboardProfile().ArrivalMomentsEnabled);
        Assert.False(new DashboardProfile().DepartureLockToastEnabled);
    }

    [Fact]
    public void BothSettings_RoundTripThroughTheRealReader()
    {
        File.WriteAllText(ProfilePath, JsonSerializer.Serialize(NonDefault, DashboardLayoutService.JsonOptions));

        var profile = DashboardLayoutService.ReadAndMigrate(ProfilePath, out _);

        Assert.False(profile!.ArrivalMomentsEnabled);
        Assert.True(profile.DepartureLockToastEnabled);
    }

    // Defect: put either setting in CustomizationSettings, or rebuild the profile instead of `CurrentProfile with`.
    [Fact]
    public async Task ASaveFromPersonalize_KeepsBothSettings()
    {
        File.WriteAllText(ProfilePath, JsonSerializer.Serialize(NonDefault, DashboardLayoutService.JsonOptions));
        var theme = new ThemeService { PostToUiThread = action => action() };
        _layoutService = new DashboardLayoutService(ProfilePath, theme);
        await _layoutService.LoadAsync();
        using var vm = new CustomizationViewModel(null!, _layoutService, theme);

        vm.ViewingBorderStyleIndex = 1;

        Assert.Equal(WatchingBorderStyles.Glow, _layoutService.CurrentProfile.WatchingBorderStyle);
        await FlushAsync();
        var onDisk = DashboardLayoutService.ReadAndMigrate(ProfilePath, out _)!;
        Assert.Equal(WatchingBorderStyles.Glow, onDisk.WatchingBorderStyle);
        Assert.False(onDisk.ArrivalMomentsEnabled);
        Assert.True(onDisk.DepartureLockToastEnabled);
    }

    // Defect: leave either field out of the `with` in SettingsViewModel.Save.
    [Fact]
    public async Task TurningThemInSettings_IsSavedToDisk()
    {
        _layoutService = new DashboardLayoutService(ProfilePath, new ThemeService { PostToUiThread = action => action() });
        await _layoutService.LoadAsync();
        var savefile = new RemexSavefileService(
            _layoutService, Mock.Of<ILauncherStorageService>(), new FileTransferRootSettingsService());
        var vm = new SettingsViewModel(
            _layoutService, new ConnectionViewModel(), null!, null!, savefile,
            new SensorAlertStore(), new SensorAlertTracker(), null!);

        vm.IsArrivalMomentsEnabled = false;
        vm.IsDepartureLockToastEnabled = true;

        Assert.False(_layoutService.CurrentProfile!.ArrivalMomentsEnabled);
        Assert.True(_layoutService.CurrentProfile.DepartureLockToastEnabled);
        await FlushAsync();
        var onDisk = DashboardLayoutService.ReadAndMigrate(ProfilePath, out _)!;
        Assert.False(onDisk.ArrivalMomentsEnabled);
        Assert.True(onDisk.DepartureLockToastEnabled);
    }

    private async Task FlushAsync()
    {
        var flush = _layoutService!.FlushAsync();
        Assert.Same(flush, await Task.WhenAny(flush, Task.Delay(TimeSpan.FromSeconds(10))));
        await flush;
    }
}
