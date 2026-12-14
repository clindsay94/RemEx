namespace Remex.Agent.Services.RemoteDesktop;

/// <summary>
/// One desktop session's in-band Stop (RemEx-vvzv5): the registry requests it, and the streaming
/// handler sends <c>stopped_by_host</c> under its own send lock and ends the stream normally.
/// </summary>
/// <remarks>
/// Telling the phone on the live socket is what lets an updated phone skip the one-minute hold: it
/// knows the stop is final, so the PC does not have to refuse its next start.
/// </remarks>
public sealed class DesktopStopNotice
{
    private readonly CancellationTokenSource _requested = new();
    private int _listening;
    private int _delivered;

    /// <summary>Cancelled when the PC user pressed Stop for this session.</summary>
    public CancellationToken Requested => _requested.Token;

    /// <summary>True while a handler is streaming and will act on <see cref="Requested"/>.</summary>
    public bool IsListening => Volatile.Read(ref _listening) == 1;

    /// <summary>True once the coded error went out on the socket.</summary>
    public bool Delivered => Volatile.Read(ref _delivered) == 1;

    /// <summary>The handler is streaming and will act on <see cref="Requested"/>.</summary>
    public void Listen() => Volatile.Write(ref _listening, 1);

    /// <summary>The handler left the streaming section; a later request goes to the cancel instead.</summary>
    public void StopListening() => Volatile.Write(ref _listening, 0);

    /// <summary>The handler sent the notice.</summary>
    public void MarkDelivered() => Volatile.Write(ref _delivered, 1);

    // CancelAsync, not Cancel: Stop runs on the UI thread, and Cancel would run the handler's
    // continuation inline there.
    internal Task RequestAsync() => _requested.CancelAsync();
}
