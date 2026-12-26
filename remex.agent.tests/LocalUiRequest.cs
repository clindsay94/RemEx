using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Remex.Desktop.Services;

namespace Remex.Agent.Tests;

/// <summary>Stands in for the PC's own UI, which proves itself with <see cref="LocalUiAuth.Token"/>.</summary>
internal static class LocalUiRequest
{
    /// <summary>A TestServer socket client that connects as the PC's own UI.</summary>
    public static WebSocketClient CreateLocalUiWebSocketClient(this TestServer server)
    {
        var client = server.CreateWebSocketClient();
        client.ConfigureRequest = request => request.Headers[LocalUiAuth.HeaderName] = LocalUiAuth.Token;
        return client;
    }

    /// <summary>What the host decides for a token-bearing request from this address.</summary>
    public static bool At(IPAddress? remoteIp)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = remoteIp;
        context.Request.Headers[LocalUiAuth.HeaderName] = LocalUiAuth.Token;
        return HostBootstrapper.IsLocalUi(context);
    }
}
