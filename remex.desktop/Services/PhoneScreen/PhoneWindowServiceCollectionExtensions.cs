using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Remex.Core.Guards;
using Remex.Core.Services.Clipboard;
using Remex.Core.Services.PhoneScreen;
using Remex.Desktop.Services.Hotkeys;
using Remex.Desktop.ViewModels;

namespace Remex.Desktop.Services.PhoneScreen;

public static class PhoneWindowServiceCollectionExtensions
{
    /// <summary>
    /// The phone window, its presenter and its Remote desktop card (RemEx-lycq5). The host's service is looked up
    /// on every use, so the window shows "no phone" in a process whose host has not registered it. A hotkey
    /// or clipboard service registered first wins, which is how tests keep the real ones out.
    /// </summary>
    public static IServiceCollection AddPhoneWindow(
        this IServiceCollection services,
        Func<IPhoneScreenService?> resolveService,
        PhoneWindowStore store)
    {
        Guard.NotNull(services);
        Guard.NotNull(resolveService);
        Guard.NotNull(store);

        services.TryAddSingleton<IGlobalHotkeyService>(_ => OperatingSystem.IsWindows()
            ? new WindowsGlobalHotkeyService()
            : new UnavailableGlobalHotkeyService());
        services.TryAddSingleton<IHostClipboard>(sp =>
            new AvaloniaHostClipboard(sp.GetRequiredService<ILogger<AvaloniaHostClipboard>>()));
        services.AddSingleton(store);
        services.AddSingleton(sp => new PhoneWindowViewModel(
            resolveService,
            sp.GetRequiredService<PhoneWindowStore>(),
            TimeProvider.System,
            sp.GetRequiredService<IHostClipboard>()));
        services.AddSingleton(sp => new PhoneWindowPresenter(sp.GetRequiredService<PhoneWindowViewModel>()));
        services.AddSingleton(sp => new PhoneWindowCardViewModel(
            sp.GetRequiredService<PhoneWindowViewModel>(),
            sp.GetRequiredService<IGlobalHotkeyService>(),
            sp.GetRequiredService<PhoneWindowPresenter>().ShowOrFocus));
        return services;
    }
}
