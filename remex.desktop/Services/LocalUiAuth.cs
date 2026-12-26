using System;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Remex.Desktop.Services.Security;

namespace Remex.Desktop.Services;

/// <summary>
/// How the host tells its own UI from any other program on this PC (RemEx-irbcw). The UI and the host
/// are one process, so a random value that never leaves memory is enough.
/// </summary>
public static class LocalUiAuth
{
    public const string HeaderName = "X-Remex-Local-Ui";

    public static string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    /// <summary>SPKI hash of this process's own TLS certificate, set by the host before it listens.</summary>
    public static string? HostSpkiHash { get; set; }

    public static bool Matches(string? presented) =>
        presented is not null
        && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(Token));

    /// <summary>
    /// Adds the token to a loopback connection. Call after the socket's certificate callback is set.
    /// </summary>
    /// <remarks>
    /// Loopback alone does not make the server ours: another program can bind the same port on
    /// 127.0.0.1. So the handshake must also present this process's certificate, which only an
    /// administrator can read, or the token is never sent.
    /// </remarks>
    public static void Attach(ClientWebSocket socket, Uri uri)
    {
        var ownHash = HostSpkiHash;
        if (ownHash is null || !uri.IsLoopback || uri.Scheme != Uri.UriSchemeWss)
            return;

        RemoteCertificateValidationCallback? inner = socket.Options.RemoteCertificateValidationCallback;
        socket.Options.RemoteCertificateValidationCallback = (sender, certificate, chain, errors) =>
            certificate is not null
            && string.Equals(CertificatePinPolicy.ComputeSpkiHash(certificate), ownHash, StringComparison.Ordinal)
            && (inner is null || inner(sender, certificate, chain, errors));
        socket.Options.SetRequestHeader(HeaderName, Token);
    }
}
