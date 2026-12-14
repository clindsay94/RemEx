using Remex.Agent.Services.PhoneScreen;
using Remex.Core.Validation;

namespace Remex.Agent.Tests;

/// <summary>
/// The single-use admission token for <c>/ws/phone-screen</c> (RemEx-lycq5, spec §3.1 step 4).
/// </summary>
public sealed class PhoneScreenOfferRegistryTests
{
    private const string PhoneA = "phone-a";
    private const string PhoneB = "phone-b";

    [Fact]
    public void ATokenIs32RandomBytesBase64Url()
    {
        var registry = new PhoneScreenOfferRegistry();

        var first = registry.Mint(PhoneA, "req-1");
        var second = registry.Mint(PhoneB, "req-2");

        Assert.True(PhoneScreenValidation.IsWellFormedToken(first));
        Assert.Equal(32, Convert.FromBase64String(ToPaddedBase64(first)).Length);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void ATokenCannotBeRedeemedTwice()
    {
        var registry = new PhoneScreenOfferRegistry();
        var token = registry.Mint(PhoneA, "req-1");

        Assert.True(registry.TryRedeem(PhoneA, token, out var requestId));
        Assert.Equal("req-1", requestId);
        Assert.False(registry.TryRedeem(PhoneA, token, out _));
    }

    [Fact]
    public void ATokenMintedForOnePhoneIsRefusedFromAnother()
    {
        var registry = new PhoneScreenOfferRegistry();
        var token = registry.Mint(PhoneA, "req-1");
        registry.Mint(PhoneB, "req-2");

        Assert.False(registry.TryRedeem(PhoneB, token, out var requestId));
        Assert.Equal(string.Empty, requestId);

        // Refusing phone B must not have spent phone A's token.
        Assert.True(registry.TryRedeem(PhoneA, token, out var mine));
        Assert.Equal("req-1", mine);
    }

    [Fact]
    public void ATokenExpiresAfterNinetySeconds()
    {
        long now = 1_000;
        var registry = new PhoneScreenOfferRegistry(() => now);
        var early = registry.Mint(PhoneA, "req-1");

        now += 89_999;
        Assert.True(registry.TryRedeem(PhoneA, early, out _));

        var late = registry.Mint(PhoneA, "req-2");
        now += 90_000;
        Assert.False(registry.TryRedeem(PhoneA, late, out _));
    }

    [Fact]
    public void ASecondMintReplacesTheFirst()
    {
        var registry = new PhoneScreenOfferRegistry();
        var first = registry.Mint(PhoneA, "req-1");
        var second = registry.Mint(PhoneA, "req-2");

        Assert.False(registry.TryRedeem(PhoneA, first, out _));
        Assert.True(registry.TryRedeem(PhoneA, second, out var requestId));
        Assert.Equal("req-2", requestId);
    }

    [Fact]
    public void RevokeSpendsThePendingToken()
    {
        var registry = new PhoneScreenOfferRegistry();
        var token = registry.Mint(PhoneA, "req-1");

        registry.Revoke(PhoneA);

        Assert.False(registry.TryRedeem(PhoneA, token, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    public void AMalformedTokenIsRefused(string? token)
    {
        var registry = new PhoneScreenOfferRegistry();
        registry.Mint(PhoneA, "req-1");

        Assert.False(registry.TryRedeem(PhoneA, token!, out _));
    }

    private static string ToPaddedBase64(string base64Url)
    {
        var s = base64Url.Replace('-', '+').Replace('_', '/');
        return s.PadRight(s.Length + ((4 - (s.Length % 4)) % 4), '=');
    }
}
