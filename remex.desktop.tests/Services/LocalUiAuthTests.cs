using System.Net;
using System.Net.Security;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Remex.Desktop.Services;
using Remex.Desktop.Services.Security;

namespace Remex.Desktop.Tests.Services;

// HostSpkiHash is process-wide, so nothing else may run while these change it.
[CollectionDefinition(nameof(LocalUiAuthCollection), DisableParallelization = true)]
public sealed class LocalUiAuthCollection;

/// <summary>RemEx-irbcw: the token only goes to a loopback server that proves it is this process.</summary>
[Collection(nameof(LocalUiAuthCollection))]
public sealed class LocalUiAuthTests : IDisposable
{
    private readonly string? _previousHash = LocalUiAuth.HostSpkiHash;
    private readonly X509Certificate2 _ours = SelfSigned();
    private readonly X509Certificate2 _impostor = SelfSigned();

    public LocalUiAuthTests() => LocalUiAuth.HostSpkiHash = CertificatePinPolicy.ComputeSpkiHash(_ours);

    public void Dispose()
    {
        LocalUiAuth.HostSpkiHash = _previousHash;
        _ours.Dispose();
        _impostor.Dispose();
    }

    private static X509Certificate2 SelfSigned()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    private static string? SentToken(ClientWebSocket socket)
    {
        var headers = (WebHeaderCollection?)typeof(ClientWebSocketOptions)
            .GetProperty("RequestHeaders", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(socket.Options);
        return headers?[LocalUiAuth.HeaderName];
    }

    private static bool Accepts(ClientWebSocket socket, X509Certificate2? certificate) =>
        socket.Options.RemoteCertificateValidationCallback!(
            socket, certificate, null, SslPolicyErrors.RemoteCertificateChainErrors);

    [Theory]
    [InlineData("wss://127.0.0.1:5005/ws")]
    [InlineData("wss://localhost:5005/ws")]
    [InlineData("wss://[::1]:5005/ws")]
    public void Attach_ToOurOwnLoopbackHost_SendsTheTokenAndPinsOurCertificate(string url)
    {
        using var socket = new ClientWebSocket();

        LocalUiAuth.Attach(socket, new Uri(url));

        Assert.Equal(LocalUiAuth.Token, SentToken(socket));
        Assert.True(Accepts(socket, _ours));
        Assert.False(Accepts(socket, _impostor));
        Assert.False(Accepts(socket, null));
    }

    [Fact]
    public void Attach_KeepsTheEarlierCertificateCheck()
    {
        using var socket = new ClientWebSocket();
        socket.Options.RemoteCertificateValidationCallback = (_, _, _, _) => false;

        LocalUiAuth.Attach(socket, new Uri("wss://127.0.0.1:5005/ws"));

        Assert.False(Accepts(socket, _ours));
    }

    [Theory]
    [InlineData("wss://192.168.1.50:5005/ws")]
    [InlineData("wss://my-pc.example:5005/ws")]
    [InlineData("ws://127.0.0.1:5005/ws")]
    public void Attach_ElsewhereOrUnencrypted_SendsNothing(string url)
    {
        using var socket = new ClientWebSocket();

        LocalUiAuth.Attach(socket, new Uri(url));

        Assert.Null(SentToken(socket));
        Assert.Null(socket.Options.RemoteCertificateValidationCallback);
    }

    [Fact]
    public void Attach_BeforeTheHostHasPublishedItsCertificate_SendsNothing()
    {
        LocalUiAuth.HostSpkiHash = null;
        using var socket = new ClientWebSocket();

        LocalUiAuth.Attach(socket, new Uri("wss://127.0.0.1:5005/ws"));

        Assert.Null(SentToken(socket));
        Assert.Null(socket.Options.RemoteCertificateValidationCallback);
    }

    [Fact]
    public void Matches_OnlyTheExactToken()
    {
        Assert.True(LocalUiAuth.Matches(LocalUiAuth.Token));
        Assert.False(LocalUiAuth.Matches(null));
        Assert.False(LocalUiAuth.Matches(""));
        Assert.False(LocalUiAuth.Matches("not-the-token"));
        Assert.False(LocalUiAuth.Matches(LocalUiAuth.Token[..^1]));
    }
}
