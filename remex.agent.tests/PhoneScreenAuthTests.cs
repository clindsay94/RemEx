using System.Net;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Remex.Agent.Services.PhoneScreen;
using Remex.Agent.Services.Security;

namespace Remex.Agent.Tests;

/// <summary>
/// Admission to <c>/ws/phone-screen</c> (RemEx-lycq5, spec §3.1), in its order: never loopback, a paired id,
/// proof of possession, and only then the single-use token. Exercised directly, without a host; the real map
/// site is covered by <see cref="PhoneScreenEndpointTests"/>.
/// </summary>
public sealed class PhoneScreenAuthTests
{
    private const string PhoneA = "phone-a";
    private const string PhoneB = "phone-b";
    private static readonly IPAddress Lan = IPAddress.Parse("192.168.1.50");

    private static PairedClientRegistry NewRegistry(params string[] paired)
    {
        var registry = new PairedClientRegistry(
            NullLogger<PairedClientRegistry>.Instance,
            Path.Combine(Path.GetTempPath(), $"remex-phone-screen-auth-{Guid.NewGuid():N}.json"));
        foreach (var id in paired)
            registry.RegisterClient(id, new byte[32]);
        return registry;
    }

    private static Task<string?> AdmitAsync(
        FakeUplinkSocket ws, string clientId, string? token, bool proves, PhoneScreenOfferRegistry offers, List<string>? order = null) =>
        HostBootstrapper.AdmitUplinkAsync(
            ws,
            clientId,
            token,
            (_, _) =>
            {
                order?.Add("proof");
                return Task.FromResult(proves);
            },
            offers,
            NullLogger.Instance,
            CancellationToken.None);

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    public void LoopbackIsRefusedEvenWithAPairedId(string address)
    {
        var (status, reason) = HostBootstrapper.EvaluatePhoneScreenAuth(IPAddress.Parse(address), PhoneA, NewRegistry(PhoneA));

        Assert.Equal(StatusCodes.Status403Forbidden, status);
        Assert.NotNull(reason);
    }

    [Fact]
    public void LoopbackWithNoIdIsRefusedToo()
    {
        // No bypass of any shape: unlike /ws/files, nothing on this PC has a reason to open the uplink.
        var (status, _) = HostBootstrapper.EvaluatePhoneScreenAuth(IPAddress.Loopback, "", NewRegistry());

        Assert.Equal(StatusCodes.Status403Forbidden, status);
    }

    [Fact]
    public void ANullRemoteAddressIsRefused()
    {
        var (status, _) = HostBootstrapper.EvaluatePhoneScreenAuth(null, PhoneA, NewRegistry(PhoneA));

        Assert.Equal(StatusCodes.Status403Forbidden, status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("unknown-phone")]
    public void AnUnpairedIdIsRefused(string clientId)
    {
        var (status, _) = HostBootstrapper.EvaluatePhoneScreenAuth(Lan, clientId, NewRegistry(PhoneA));

        Assert.Equal(StatusCodes.Status401Unauthorized, status);
    }

    [Fact]
    public void APairedPhoneOnTheLanGoesOnToTheChallenge()
    {
        var (status, reason) = HostBootstrapper.EvaluatePhoneScreenAuth(Lan, PhoneA, NewRegistry(PhoneA));

        Assert.Equal((StatusCodes.Status200OK, (string?)null), (status, reason));
    }

    [Fact]
    public async Task TheTokenIsNotSpentWhenProofFails()
    {
        var offers = new PhoneScreenOfferRegistry();
        var token = offers.Mint(PhoneA, "req-1");
        var ws = new FakeUplinkSocket();

        Assert.Null(await AdmitAsync(ws, PhoneA, token, proves: false, offers));

        Assert.Equal(WebSocketCloseStatus.PolicyViolation, ws.ClosedWith);
        // A phone that cannot prove it is PhoneA must not be able to burn PhoneA's token.
        Assert.True(offers.TryRedeem(PhoneA, token, out var requestId));
        Assert.Equal("req-1", requestId);
    }

    [Fact]
    public async Task AWrongTokenClosesTheSocket()
    {
        var offers = new PhoneScreenOfferRegistry();
        var token = offers.Mint(PhoneA, "req-1");
        var ws = new FakeUplinkSocket();

        Assert.Null(await AdmitAsync(ws, PhoneA, new string('B', 43), proves: true, offers));
        Assert.Null(await AdmitAsync(new FakeUplinkSocket(), PhoneA, null, proves: true, offers));

        Assert.Equal(WebSocketCloseStatus.PolicyViolation, ws.ClosedWith);
        Assert.True(offers.TryRedeem(PhoneA, token, out _));
    }

    [Fact]
    public async Task ATokenMintedForAnotherPhoneIsRefused()
    {
        var offers = new PhoneScreenOfferRegistry();
        var token = offers.Mint(PhoneB, "req-1");

        Assert.Null(await AdmitAsync(new FakeUplinkSocket(), PhoneA, token, proves: true, offers));
    }

    [Fact]
    public async Task ProofThenTheRightTokenAdmitsItsRequestOnce()
    {
        var offers = new PhoneScreenOfferRegistry();
        var token = offers.Mint(PhoneA, "req-1");
        var ws = new FakeUplinkSocket();
        var order = new List<string>();

        Assert.Equal("req-1", await AdmitAsync(ws, PhoneA, token, proves: true, offers, order));

        Assert.Equal(["proof"], order);
        Assert.Null(ws.ClosedWith);
        Assert.Null(await AdmitAsync(new FakeUplinkSocket(), PhoneA, token, proves: true, offers));
    }
}
