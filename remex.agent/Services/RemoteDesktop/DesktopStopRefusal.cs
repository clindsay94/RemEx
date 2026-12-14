using System.Net.WebSockets;
using Remex.Core;
using Remex.Core.Messages;
using Remex.Core.Models;

namespace Remex.Agent.Services.RemoteDesktop;

/// <summary>
/// What a phone held by <see cref="DesktopSessionRegistry.StopHold"/> is told when it opens a new
/// <c>/ws/desktop</c> (RemEx-vvzv5): one coded <c>desktop_error</c>, then a normal close, and no capture.
/// <see cref="Message"/> is also the in-band notice a live stream gets when Stop is pressed.
/// </summary>
public static class DesktopStopRefusal
{
    /// <summary>English fallback for clients that do not read the code.</summary>
    public const string EnglishText = "Your PC stopped the screen view. You can start it again in a minute.";

    /// <summary>The message the refused phone receives.</summary>
    public static RemexMessage Message() => new()
    {
        Type = MessageTypes.DesktopError,
        ErrorText = DesktopErrorCodes.Format(DesktopErrorCodes.StoppedByHost, EnglishText),
    };

    /// <summary>Sends <see cref="Message"/> and closes normally. Best effort: the phone may already be gone.</summary>
    public static async Task RefuseAsync(WebSocket webSocket, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(webSocket);
        try
        {
            await MessageSerializer.SendAsync(webSocket, Message(), ct);
            if (webSocket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                await webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "stopped by host", ct);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // Nothing to tell a phone that has already gone.
        }
    }
}
