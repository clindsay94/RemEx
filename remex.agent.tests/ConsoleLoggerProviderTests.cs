using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Remex.Core.Logging;
using Remex.Desktop.Services;

namespace Remex.Agent.Tests;

// RemEx-ctcxv.2: the WinExe has no console, so on Windows neither the host nor the UI container may carry a
// ConsoleLoggerProvider (it parks a processor thread and formats every line for nobody). Linux keeps it.
public sealed class ConsoleLoggerProviderTests : IClassFixture<RemexHostFactory>
{
    private readonly RemexHostFactory _factory;

    public ConsoleLoggerProviderTests(RemexHostFactory factory) => _factory = factory;

    [WindowsOnlyFact("The WinExe has no console on Windows.")]
    public void Host_OnWindows_HasNoConsoleProvider_ButKeepsInMemory()
    {
        var providers = _factory.Services.GetServices<ILoggerProvider>().ToList();

        Assert.DoesNotContain(providers, p => p is ConsoleLoggerProvider);
        Assert.Contains(providers, p => p is InMemoryLoggerProvider);
    }

    [WindowsOnlyFact("The WinExe has no console on Windows.")]
    public void UiContainer_OnWindows_HasNoConsoleProvider_ButKeepsInMemory()
    {
        var providers = BuildUiProviders();

        Assert.DoesNotContain(providers, p => p is ConsoleLoggerProvider);
        Assert.Contains(providers, p => p is InMemoryLoggerProvider);
    }

    [LinuxOnlyFact("Linux runs from a terminal or journald, which reads stdout.")]
    public void Host_OnLinux_KeepsConsoleProvider()
    {
        Assert.Contains(_factory.Services.GetServices<ILoggerProvider>(), p => p is ConsoleLoggerProvider);
    }

    [LinuxOnlyFact("Linux runs from a terminal or journald, which reads stdout.")]
    public void UiContainer_OnLinux_KeepsConsoleProvider()
    {
        Assert.Contains(BuildUiProviders(), p => p is ConsoleLoggerProvider);
    }

    private static List<ILoggerProvider> BuildUiProviders()
    {
        var services = new ServiceCollection();
        CommandModeContext.ConfigureServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        return provider.GetServices<ILoggerProvider>().ToList();
    }
}
