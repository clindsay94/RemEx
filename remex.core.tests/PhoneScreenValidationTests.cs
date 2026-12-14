using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Validation;

namespace Remex.Core.Tests;

/// <summary>
/// What the PC accepts from a phone about its screen stream (RemEx-lycq5, spec §3.3). Every one of these
/// arrives from the network, so each bound is a rule the PC's decoder and window rely on.
/// </summary>
public class PhoneScreenValidationTests
{
    private const string Token = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private static PhoneScreenMetaPayload Meta(
        int width = 1080, int height = 2400, int rotation = 0, int fps = 30, string? scope = "screen") => new()
    {
        SessionId = "req-1",
        StreamSerial = 1,
        Width = width,
        Height = height,
        Rotation = rotation,
        Fps = fps,
        BitrateKbps = 6000,
        EncoderName = "c2.qti.avc.encoder",
        CapturedScope = scope!,
    };

    [Fact]
    public void AcceptsAValidMeta()
    {
        Assert.True(PhoneScreenValidation.TryValidateMeta(Meta(), out var error), error);
        Assert.True(PhoneScreenValidation.TryValidateMeta(Meta(width: 1, height: 8192, rotation: 270, fps: 120, scope: "app"), out error), error);
        Assert.True(PhoneScreenValidation.TryValidateMeta(Meta() with { EncoderName = null }, out error), error);
    }

    [Theory]
    [InlineData(0, 2400)]
    [InlineData(-1, 2400)]
    [InlineData(8193, 2400)]
    [InlineData(1080, 0)]
    [InlineData(1080, -2400)]
    [InlineData(1080, 8193)]
    public void RejectsDimensionsOutsideOneTo8192(int width, int height)
    {
        Assert.False(PhoneScreenValidation.TryValidateMeta(Meta(width: width, height: height), out var error));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(45)]
    [InlineData(-90)]
    [InlineData(360)]
    [InlineData(450)]
    public void RejectsARotationThatIsNotAQuarterTurn(int rotation) =>
        Assert.False(PhoneScreenValidation.TryValidateMeta(Meta(rotation: rotation), out _));

    [Theory]
    [InlineData(0)]
    [InlineData(-30)]
    [InlineData(121)]
    public void RejectsFpsOutsideOneTo120(int fps) =>
        Assert.False(PhoneScreenValidation.TryValidateMeta(Meta(fps: fps), out _));

    [Theory]
    [InlineData("window")]
    [InlineData("Screen")]
    [InlineData("")]
    [InlineData(null)]
    public void RejectsAnUnknownCapturedScope(string? scope) =>
        Assert.False(PhoneScreenValidation.TryValidateMeta(Meta(scope: scope), out _));

    [Fact]
    public void RejectsAMetaWithABadSessionSerialBitrateOrEncoderName()
    {
        Assert.False(PhoneScreenValidation.TryValidateMeta(null, out _));
        Assert.False(PhoneScreenValidation.TryValidateMeta(Meta() with { SessionId = "" }, out _));
        Assert.False(PhoneScreenValidation.TryValidateMeta(Meta() with { StreamSerial = -1 }, out _));
        Assert.False(PhoneScreenValidation.TryValidateMeta(Meta() with { BitrateKbps = 0 }, out _));
        Assert.False(PhoneScreenValidation.TryValidateMeta(Meta() with { BitrateKbps = PhoneScreenValidation.MaxBitrateKbps + 1 }, out _));
        Assert.False(PhoneScreenValidation.TryValidateMeta(Meta() with { EncoderName = "enc\u0007oder" }, out _));
        Assert.False(PhoneScreenValidation.TryValidateMeta(Meta() with { EncoderName = new string('e', 129) }, out _));
    }

    // Capabilities are additive: the host ignores what it does not use rather than ending the session.
    [Fact]
    public void AcceptsAnyMetaCapabilities()
    {
        Assert.True(PhoneScreenValidation.TryValidateMeta(Meta() with { Capabilities = new() { Control = true, Typing = true } }, out var error), error);
        Assert.True(PhoneScreenValidation.TryValidateMeta(Meta() with { Capabilities = new() { Control = true } }, out error), error);
        Assert.True(PhoneScreenValidation.TryValidateMeta(Meta() with { Capabilities = new() }, out error), error);
        Assert.True(PhoneScreenValidation.TryValidateMeta(Meta() with { Capabilities = new() { Typing = true } }, out error), error);
        Assert.True(PhoneScreenValidation.TryValidateMeta(Meta() with { Capabilities = new() { Control = true, Apps = true, Copy = true } }, out error), error);
    }

    [Theory]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]   // 42
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")] // 44
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]  // padded
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA+")]  // base64, not base64url
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA/")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA ")]
    [InlineData("")]
    [InlineData(null)]
    public void RejectsAMalformedToken(string? token) =>
        Assert.False(PhoneScreenValidation.IsWellFormedToken(token));

    [Fact]
    public void AcceptsAWellFormedToken()
    {
        Assert.True(PhoneScreenValidation.IsWellFormedToken(Token));
        Assert.True(PhoneScreenValidation.IsWellFormedToken("abcdefghijklmnopqrstuvwxyz-_ABCDEFGHIJ01234"));

        var minted = Convert.ToBase64String(new byte[32]).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.True(PhoneScreenValidation.IsWellFormedToken(minted));
    }

    [Theory]
    [InlineData("3f2c9a1e-7b44-4c1a-9e0b-0d6a2f3e4b5c", true)]
    [InlineData("0123456789abcdef0123456789abcdef", true)]
    [InlineData("a", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("has space", false)]
    [InlineData("semi;colon", false)]
    [InlineData("ünïcode", false)]
    public void IdsAreShortAndPlain(string? id, bool expected) =>
        Assert.Equal(expected, PhoneScreenValidation.IsWellFormedId(id));

    [Fact]
    public void ALongIdIsRefused()
    {
        Assert.True(PhoneScreenValidation.IsWellFormedId(new string('a', PhoneScreenValidation.MaxIdLength)));
        Assert.False(PhoneScreenValidation.IsWellFormedId(new string('a', PhoneScreenValidation.MaxIdLength + 1)));
    }

    [Fact]
    public void AResponseNeedsAUsableRequestId()
    {
        var ok = new PhoneScreenResponsePayload { RequestId = "req-1", Accepted = false, Reason = "declined" };

        Assert.True(PhoneScreenValidation.TryValidateResponse(ok, out var error), error);
        Assert.True(PhoneScreenValidation.TryValidateResponse(ok with { Accepted = true, Reason = null }, out error), error);
        Assert.False(PhoneScreenValidation.TryValidateResponse(ok with { RequestId = "" }, out _));
        Assert.False(PhoneScreenValidation.TryValidateResponse(null, out _));
    }

    [Fact]
    public void AStateIsStartedOrStoppedForAUsableSession()
    {
        var ok = new PhoneScreenStatePayload { SessionId = "req-1", State = PhoneScreenStates.Stopped, Reason = "user" };

        Assert.True(PhoneScreenValidation.TryValidateState(ok, out var error), error);
        Assert.True(PhoneScreenValidation.TryValidateState(ok with { State = PhoneScreenStates.Started, Reason = null }, out error), error);
        Assert.False(PhoneScreenValidation.TryValidateState(ok with { State = "paused" }, out _));
        Assert.False(PhoneScreenValidation.TryValidateState(ok with { SessionId = "a b" }, out _));
        Assert.False(PhoneScreenValidation.TryValidateState(null, out _));
    }

    [Fact]
    public void AnOfferNeedsAUsableOfferId()
    {
        Assert.True(PhoneScreenValidation.TryValidateOffer(new PhoneScreenOfferPayload { OfferId = "offer-7" }, out var error), error);
        Assert.False(PhoneScreenValidation.TryValidateOffer(new PhoneScreenOfferPayload(), out _));
        Assert.False(PhoneScreenValidation.TryValidateOffer(null, out _));
    }

    [Theory]
    [InlineData("declined", "declined")]
    [InlineData("thermal", "thermal")]
    [InlineData("some_new_reason", "some_new_reason")]
    [InlineData("Declined", "unknown")]
    [InlineData("The phone said no", "unknown")]
    [InlineData("", "unknown")]
    [InlineData(null, "unknown")]
    [InlineData("abcdefghijklmnopqrstuvwxyzabcdef", "abcdefghijklmnopqrstuvwxyzabcdef")]
    [InlineData("abcdefghijklmnopqrstuvwxyzabcdefg", "unknown")]
    public void NormalizeReasonKeepsOnlyAMachineCode(string? reason, string expected) =>
        Assert.Equal(expected, PhoneScreenValidation.NormalizeReason(reason));
}
