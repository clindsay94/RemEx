using Microsoft.Extensions.DependencyInjection;
using Remex.Core.Services.Clipboard;
using Remex.Desktop.Services.Hotkeys;
using Remex.Desktop.Services.PhoneScreen;

namespace Remex.Desktop.Render.Tests;

internal static class TestPhoneWindowServices
{
    /// <summary>The phone window's registrations for a shell that may open Remote desktop: no host, no real hotkey.</summary>
    public static IServiceCollection AddTestPhoneWindow(this IServiceCollection services) => services
        .AddSingleton<IGlobalHotkeyService>(new UnavailableGlobalHotkeyService())
        .AddSingleton<IHostClipboard>(new FakeHostClipboard())
        .AddPhoneWindow(() => null, new PhoneWindowStore(
            Path.Combine(Path.GetTempPath(), "remex-phone-window-" + Guid.NewGuid().ToString("N") + ".json")));
}
