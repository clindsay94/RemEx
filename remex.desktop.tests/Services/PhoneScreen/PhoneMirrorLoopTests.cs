using FluentAssertions;
using Remex.Core.Models;
using Remex.Desktop.Services;
using Remex.Desktop.Services.PhoneScreen;

namespace Remex.Desktop.Tests.Services.PhoneScreen;

public class PhoneMirrorLoopTests
{
    private static readonly DesktopDisplayInfo Primary = new()
    {
        DisplayId = "D1", IsPrimary = true, Left = 0, Top = 0, Width = 1920, Height = 1080,
    };

    private static DesktopViewer Viewer(string clientId) =>
        new(clientId, clientId + " phone", DesktopCaptureMode.Monitor, [Primary]);

    [Fact]
    public void AnotherPhoneViewingThePcIsNotALoop()
    {
        PhoneMirrorLoop.IsLoop("phone-a", [Viewer("phone-b")]).Should().BeFalse();
    }

    [Fact]
    public void TheSamePhoneViewingThePcIsALoop()
    {
        PhoneMirrorLoop.IsLoop("phone-a", [Viewer("phone-b"), Viewer("phone-a")]).Should().BeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("PHONE-A")]
    public void NoSessionOrADifferentlyCasedIdIsNotALoop(string? sessionClientId)
    {
        PhoneMirrorLoop.IsLoop(sessionClientId, [Viewer("phone-a")]).Should().BeFalse();
    }

    [Fact]
    public void NobodyViewingIsNotALoop()
    {
        PhoneMirrorLoop.IsLoop("phone-a", []).Should().BeFalse();
    }
}
