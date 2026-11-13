using Remex.Core.Models;
using Remex.Core.Native;

namespace Remex.Core.Tests;

/// <summary>
/// The input-path recovery (<c>SendInputAsync</c> / <c>SendPointerBatchAsync</c> restarting a dropped
/// stream) resends the last start's config (RemEx-vvzv5). It used to send an empty config, so the
/// recovered stream lost the client's capabilities: no cursor state, and no <c>supportsStopNotice</c>.
/// </summary>
public sealed class DesktopRecoveryConfigTests
{
    private static DesktopConfig PhoneStart() => new()
    {
        Quality = 70,
        TargetFps = 60,
        DesktopProtocolVersion = 1,
        CaptureMode = DesktopCaptureMode.Monitor,
        DisplayId = "D2",
        DisplayListVersion = 4,
        ClientCapabilities = new DesktopClientCapabilities
        {
            SupportsDisplaySelection = true,
            SupportsFrameEnvelope = true,
            SupportsCursorState = true,
            SupportsCursorShape = true,
            SupportsBinaryCursor = true,
            SupportsStopNotice = true,
        },
    };

    [Fact]
    public void BeforeAnyStart_RecoveryUsesTheEmptyDefault()
    {
        var client = new RemexDesktopClient();

        Assert.Null(client.RecoveryConfig().ClientCapabilities);
    }

    // Defect: make RecoveryConfig return DefaultConfig again.
    [Fact]
    public void AfterAStart_RecoveryKeepsTheCapabilitiesAndTarget_ButDropsTheStaleCatalogVersion()
    {
        var client = new RemexDesktopClient();
        var start = PhoneStart();

        client.RememberStartConfig(start);
        var recovery = client.RecoveryConfig();

        Assert.Equal(start.ClientCapabilities, recovery.ClientCapabilities);
        Assert.True(recovery.ClientCapabilities!.SupportsStopNotice);
        Assert.True(recovery.ClientCapabilities.SupportsCursorState);
        Assert.Equal(DesktopCaptureMode.Monitor, recovery.CaptureMode);
        Assert.Equal("D2", recovery.DisplayId);
        Assert.Equal(70, recovery.Quality);
        // A catalog version from before the drop would make the host refuse the restart.
        Assert.Null(recovery.DisplayListVersion);
    }

    [Fact]
    public void ARecoveryRestart_DoesNotOverwriteTheRememberedStart()
    {
        var client = new RemexDesktopClient();
        client.RememberStartConfig(PhoneStart());

        // What a recovery with nothing remembered would pass.
        client.RememberStartConfig(new RemexDesktopClient().RecoveryConfig());

        Assert.True(client.RecoveryConfig().ClientCapabilities!.SupportsStopNotice);
    }
}
