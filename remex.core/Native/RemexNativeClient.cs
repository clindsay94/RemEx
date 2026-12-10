using System.Buffers;
using System.Collections.Concurrent;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Remex.Core.Messages;
using Remex.Core.Models;
using Remex.Core.Models.IPC;
using Remex.Core.Serialization;

namespace Remex.Core.Native;

/// <summary>
/// A native-optimized WebSocket client for RemEx communication.
/// Handles persistent connection, telemetry streaming, and command dispatching.
/// </summary>
public sealed class RemexNativeClient : IDisposable, IAsyncDisposable
{
    private static readonly Lazy<RemexNativeClient> Instance = new(() => new RemexNativeClient());
    public static RemexNativeClient Current => Instance.Value;

    private ClientWebSocket? _webSocket;

    /// <summary>
    /// Latency, measured from the ping/pong round trip (RemEx-s2ksi).
    /// </summary>
    /// <remarks>
    /// Not yet surfaced to callers beyond this type. RemEx-93n2 owns exposing it to Kotlin, and
    /// warns that a new callback has to be wired fully through AndroidNativeExports and
    /// RemexCoreClient "or it silently drops" — so it is measured here and left for that work rather
    /// than half-plumbed.
    /// </remarks>
    private readonly Remex.Core.Services.RoundTripTracker _roundTrip = new();

    /// <summary>The smoothed round-trip time in milliseconds, or null before the first pong.</summary>
    public double? RoundTripMilliseconds => _roundTrip.RoundTripMilliseconds;
    private CancellationTokenSource? _connectionCts;
    private Task? _receiveLoopTask;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<CommandResponse>> _pendingCommands = new();
    private long _commandIdCounter;
    // ClientWebSocket.SendAsync is not safe for concurrent calls. The outbound queue
    // serializes file-transfer / launcher / etc. messages, but SendCommandAsync also
    // invokes SendMessageAsync directly — a command racing with a chunk flood would
    // throw "There is already one outstanding 'SendAsync'". Guard every send.
    private readonly SemaphoreSlim _sendGate = new(1, 1);

    public event Action<TelemetryPayload>? TelemetryReceived;
    public event Action<List<Remex.Core.Models.AppEntry>>? LauncherEntriesReceived;
    public event Action<List<Remex.Core.Models.ProcessInfo>>? ProcessListReceived;
    public event Action<bool>? ConnectionStateChanged;
    /// <summary>
    /// The host accepted our reconnect proof: the control socket is paired and every gated send is
    /// now honoured. Fires strictly after <see cref="ConnectionStateChanged"/>(true) and never on a
    /// failed proof. Pairing-gated sends (theme_sync) key off this, not off the open (RemEx-0vpw5).
    /// </summary>
    public event Action? Authenticated;
    public event Action<RemexMessage>? MessageReceived;
    public event Action<string>? ConnectionFailed;

    public bool IsConnected => _webSocket?.State == WebSocketState.Open;

    private RemexNativeClient() { }

    private string? _clientId;

    public string? ClientId
    {
        get => _clientId;
        set => _clientId = value;
    }

    // PAIR-1: the reconnect secret (the pairing session key) the host uses to challenge us on
    // reconnect. Base64-encoded; null when this client has never paired (a fresh pairing is then
    // required). Decoded lazily when a challenge arrives.
    private string? _reconnectSecretBase64;

    /// <summary>
    /// VULN-2 (RemEx-s032.2): the base64 reconnect secret this control client authenticated with,
    /// shared with the sibling <see cref="RemexDesktopClient"/> so the <c>/ws/desktop</c> channel can
    /// answer the host's proof-of-possession challenge without re-plumbing the secret up from Kotlin.
    /// Null before the first paired connect.
    /// </summary>
    internal string? ReconnectSecretBase64 => _reconnectSecretBase64;

    /// <summary>
    /// Fail-closed guard (RemEx-s032.5 / VULN-5). The JNI trust-manager overrides exported by
    /// <c>AndroidNativeExports</c> unconditionally force the Android OS trust manager to accept ANY
    /// certificate — by design, because <see cref="ClientWebSocket.Options"/>'s
    /// <c>RemoteCertificateValidationCallback</c> is meant to be the sole authority for TLS trust on this
    /// connection. If that callback were ever installed conditionally (only when a pin is present) and a
    /// caller connected with no pin, <see cref="SslStream"/> would fall through to the OS trust manager —
    /// which the JNI overrides force to accept anything — and TLS would silently accept ANY certificate
    /// (full MITM). Calling this before <see cref="ConnectAsync"/> touches the socket makes an empty pin
    /// impossible to reach in production: no pin, no connection, full stop.
    /// </summary>
    internal static void EnsurePinnedOrThrow(string? spkiHash)
    {
        if (string.IsNullOrWhiteSpace(spkiHash))
        {
            throw new InvalidOperationException(
                "Refusing to connect without a pinned certificate SPKI hash (fail-closed).");
        }
    }

    public async Task ConnectAsync(
        string host,
        int port,
        string? spkiHash = null,
        string? clientId = null,
        string? reconnectSecretBase64 = null,
        CancellationToken ct = default)
    {
        EnsurePinnedOrThrow(spkiHash);

        _clientId = clientId;
        _reconnectSecretBase64 = reconnectSecretBase64;
        await DisconnectAsync();

        // From here the fields belong to this connection; a DisconnectAsync that began before this
        // line sees the generation move and leaves them alone (review R5).
        Interlocked.Increment(ref _connectionGeneration);
        _connectionCts = new CancellationTokenSource();
        var connectionToken = _connectionCts.Token;
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(connectionToken, ct);

        // Force wss:// for 2.0
        var wsUri = new Uri($"wss://{host}:{port}{RemexConstants.WebSocketPath}");
        _webSocket = new ClientWebSocket();
        // A half-open link must become a detected drop, not a parked receive loop (perf audit P0-12).
        SocketLiveness.ApplyKeepAlive(_webSocket.Options);
        // P1-24: this is the telemetry/control socket - repetitive JSON (the same field names, and
        // often similar values, on every tick) compresses well with no payload-shape change. NOT
        // applied to /ws/desktop (RemexDesktopClient): that channel carries already-compressed H.264
        // /MJPEG frames, where deflate would spend CPU for no size win.
        //
        // CONTEXT TAKEOVER IS EXPLICITLY DISABLED IN BOTH DIRECTIONS - do not "simplify" this back to
        // `new WebSocketDeflateOptions()`. SPKI pinning (VULN-5) blocks an ACTIVE MITM from injecting
        // content, but it does not block a PASSIVE observer on the same network from seeing TLS
        // record lengths, and this stream legitimately carries attacker-reachable content alongside
        // secrets: PingPongHandler pushes MediaState (title/artist an attacker's browser tab can set
        // via the OS media-session API) and ClipboardContent (which can hold a password-manager
        // secret) on the SAME connection. With context takeover ON, a compression dictionary persists
        // across messages, so a secret sent in one message stays in the deflate window and a later
        // attacker-chosen title compresses against it - the classic CRIME/BREACH oracle. With context
        // takeover OFF, each message compresses independently: no message's compressed size can leak
        // information about a DIFFERENT message's content, closing that oracle while still shrinking
        // the repeated field names within any single message.
        _webSocket.Options.DangerousDeflateOptions = new WebSocketDeflateOptions
        {
            ClientContextTakeover = false,
            ServerContextTakeover = false,
        };

        // P1-22: routine connect steps at DEBUG/INFO, not ERROR - this whole block runs on every
        // connect attempt and is repeated by the offline heartbeat's retries, so every line here
        // multiplied with every retry. Only genuine validation failures below stay at ERROR.
        JniHelper.AndroidLogE("RemexNative", $"Attempting connection to {wsUri}", JniHelper.LogPriorityDebug);

        // Defense in depth: ALWAYS install the validation callback (never leave the socket to fall
        // through to the OS trust manager), and reject outright if somehow reached with no pin
        // configured. EnsurePinnedOrThrow above already guarantees spkiHash is non-empty here, but this
        // callback stands on its own so a future refactor of the early guard can't silently reopen VULN-5.
        _webSocket.Options.RemoteCertificateValidationCallback = (sender, cert, chain, errors) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(spkiHash))
                {
                    JniHelper.AndroidLogE("RemexNative", "Certificate validation rejected: no SPKI pin configured (fail-closed).");
                    return false;
                }

                JniHelper.AndroidLogE("RemexNative", $"SSL Validation Callback triggered. Errors: {errors}", JniHelper.LogPriorityDebug);

                if (cert == null)
                {
                    JniHelper.AndroidLogE("RemexNative", "Certificate validation failed: Remote certificate is null");
                    return false;
                }

                // Log cert info
                JniHelper.AndroidLogE("RemexNative", $"Cert Subject: {cert.Subject}", JniHelper.LogPriorityDebug);
                JniHelper.AndroidLogE("RemexNative", $"Cert Issuer: {cert.Issuer}", JniHelper.LogPriorityDebug);

                // Use the raw data to avoid potential PAL object mapping issues
                byte[] rawData = cert.Export(X509ContentType.Cert);
                if (rawData == null || rawData.Length == 0)
                {
                    JniHelper.AndroidLogE("RemexNative", "Failed to export raw certificate data");
                    return false;
                }

                using var cert2 = X509CertificateLoader.LoadCertificate(rawData);
                var spkiInfo = cert2.PublicKey.ExportSubjectPublicKeyInfo();
                var actualHash = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(spkiInfo));

                JniHelper.AndroidLogE("RemexNative", $"Actual SPKI Hash: {actualHash}", JniHelper.LogPriorityDebug);
                JniHelper.AndroidLogE("RemexNative", $"Expected SPKI Hash: {spkiHash}", JniHelper.LogPriorityDebug);

                if (actualHash == spkiHash)
                {
                    JniHelper.AndroidLogE("RemexNative", "Certificate hash matches! Validation successful.", JniHelper.LogPriorityDebug);
                    return true;
                }

                // Review fix (P1-22): the hash values themselves stay in the ERROR line, not just
                // the DEBUG ones above - is_loggable now genuinely drops DEBUG on-device, so a
                // stale-pin mismatch would otherwise log only "Rejecting connection" with no way to
                // diagnose it short of `setprop log.tag.RemexNative DEBUG` on the device.
                JniHelper.AndroidLogE(
                    "RemexNative",
                    $"Certificate mismatch! Rejecting connection. Actual SPKI Hash: {actualHash}, Expected SPKI Hash: {spkiHash}");
                return false;
            }
            catch (Exception ex)
            {
                JniHelper.AndroidLogE("RemexNative", $"CRITICAL ERROR in validation callback: {ex.Message}");
                JniHelper.AndroidLogE("RemexNative", ex.ToString());
                return false;
            }
        };

        try
        {
            await _webSocket.ConnectAsync(wsUri, linkedCts.Token);
            JniHelper.AndroidLogE("RemexNative", "Successfully connected to remote server", JniHelper.LogPriorityInfo);
            ConnectionStateChanged?.Invoke(true);
            _receiveLoopTask = Task.Run(() => ReceiveLoopAsync(connectionToken));

            // PAIR-1 kickoff: the host issues its reconnect challenge lazily, on the first inbound
            // message that carries our clientId (PingPongHandler). Nothing else is guaranteed to
            // send until the user opens a screen that talks (historically only the Task Manager
            // page did), so nudge the handshake NOW with a gate-exempt ping — SendMessageAsync
            // stamps ClientId/ProtocolVersion, the host answers with reconnect_challenge, and
            // RespondToReconnectChallenge completes authentication with no user action. Skipped
            // when this client has never paired (no clientId → nothing to authenticate with).
            // Failure is non-fatal: any later send re-triggers the challenge. (RemEx-moqo)
            if (!string.IsNullOrEmpty(_clientId))
            {
                try
                {
                    await SendMessageAsync(
                        new RemexMessage { Type = MessageTypes.Ping, Timestamp = DateTime.UtcNow.Ticks },
                        linkedCts.Token);
                    JniHelper.AndroidLogE("RemexNative", "Sent post-connect kickoff ping (pairing handshake nudge).", JniHelper.LogPriorityDebug);
                }
                catch (Exception pingEx)
                {
                    JniHelper.AndroidLogE("RemexNative", $"Kickoff ping failed (non-fatal): {pingEx.Message}", JniHelper.LogPriorityWarn);
                }
            }
        }
        catch (Exception ex)
        {
            JniHelper.AndroidLogE("RemexNative", $"ConnectAsync failed: {ex.Message}");
            
            var currentEx = ex.InnerException;
            int depth = 0;
            while (currentEx != null && depth < 5)
            {
                JniHelper.AndroidLogE("RemexNative", $"Inner exception [{depth}]: {currentEx.GetType().Name} - {currentEx.Message}");
                currentEx = currentEx.InnerException;
                depth++;
            }

            ConnectionStateChanged?.Invoke(false);
            ConnectionFailed?.Invoke(ex.Message);
            throw;
        }
    }

    /// <summary>Moves when <see cref="ConnectAsync"/> takes over the connection fields.</summary>
    private int _connectionGeneration;

    /// <summary>
    /// Test seam: runs inside <see cref="DisconnectAsync"/> after the receive loop has drained, the
    /// await a connect started from another thread can slip in behind.
    /// </summary>
    internal Func<Task>? AfterReceiveLoopDrainedForTests { get; set; }

    public async Task DisconnectAsync()
    {
        // SNAPSHOT, THEN TOUCH ONLY THE SNAPSHOT (review R5). DisconnectNative runs this on the thread
        // pool, so a ConnectAsync can install a new socket while it awaits; re-reading the fields after
        // an await used to close that new connection and report it dropped.
        var generation = Volatile.Read(ref _connectionGeneration);
        var cts = _connectionCts;
        var receiveLoop = _receiveLoopTask;
        var socket = _webSocket;

        try { cts?.Cancel(); } catch (ObjectDisposedException) { /* another disconnect already finished with it */ }
        if (receiveLoop != null)
        {
            try { await receiveLoop; } catch { /* draining the receive loop after cancelling it - whatever it surfaces describes the shutdown, not a fault */ }
        }

        if (AfterReceiveLoopDrainedForTests is { } drained)
            await drained();
        if (socket != null)
        {
            await SocketLiveness.CloseOrAbortAsync(socket);
            socket.Dispose();
        }

        // A connect that started meanwhile owns the fields and has reported its own state.
        if (Volatile.Read(ref _connectionGeneration) != generation)
            return;

        Interlocked.CompareExchange(ref _webSocket, null, socket);
        Interlocked.CompareExchange(ref _connectionCts, null, cts);
        _ = Interlocked.CompareExchange(ref _receiveLoopTask, null, receiveLoop);
        cts?.Dispose();
        ConnectionStateChanged?.Invoke(false);
    }

    public async Task<CommandResponse> SendCommandAsync(CommandRequest request, CancellationToken ct = default)
    {
        if (!IsConnected) return new CommandResponse(false, "Client is not connected.", null);

        var id = Interlocked.Increment(ref _commandIdCounter).ToString();
        var tcs = new TaskCompletionSource<CommandResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingCommands[id] = tcs;

        var message = new RemexMessage
        {
            Type = MessageTypes.Command,
            ProtocolVersion = 2,
            ClientId = _clientId,
            CommandAction = request.Action,
            CommandParameters = request.Parameters,
            Timestamp = DateTime.UtcNow.Ticks,
            // Set CorrelationId so the host can echo it back; the receive-side
            // HandleMessage lookup resolves the correct pending TCS by this ID.
            CorrelationId = id,
        };

        try
        {
            // THE BUDGET COVERS THE SEND, NOT JUST THE REPLY (RemEx-66rf). It used to be created
            // AFTER SendMessageAsync had already been awaited on the caller's token — and the caller
            // is HandleDispatchCommand, which passes CancellationToken.None. That left two unbounded
            // waits inside the send: `_sendGate.WaitAsync`, which a file-transfer chunk flood can
            // hold (see the gate's own note above), and `_webSocket.SendAsync` on a half-open socket,
            // which blocks for the OS retransmit timeout — minutes on Android.
            //
            // Harmless while nothing waited on this method. Now that the JNI export blocks on it, an
            // unbounded send parks a Dispatchers.IO thread that coroutine cancellation cannot
            // reclaim: there is no suspension point inside a native frame, so the thread is gone
            // until the socket gives up. Sixty-four of those is every IO-dispatched coroutine in the
            // app. The timeout has to start before the first await, not after it.
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

            await SendMessageAsync(message, linkedCts.Token);

            return await tcs.Task.WaitAsync(linkedCts.Token);
        }
        catch (OperationCanceledException)
        {
            return new CommandResponse(false, "Command timed out.", null);
        }
        catch (Exception ex)
        {
            return new CommandResponse(false, $"Error sending command: {ex.Message}", ex.ToString());
        }
        finally
        {
            _pendingCommands.TryRemove(id, out _);
        }
    }

    /// <summary>
    /// What this client build can do, told to the host on every message (RemEx-vyhm).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>SupportsConsentPrompt</c> is true because the Kotlin layer that ships in the same APK as this
    /// library renders the routed consent sheet (<c>RemoteConsentResponder</c>). They cannot skew by
    /// BUILD — there is no way to get this <c>.so</c> without the Kotlin that handles
    /// <c>file_consent_request</c> — which is why the claim is hardcoded here rather than asserted by
    /// Kotlin across the JNI boundary.
    /// </para>
    /// <para>
    /// They CAN skew by runtime state, and this claim is deliberately the optimistic side of that. The
    /// handler lives in <c>AndroidFileTransferHost</c>'s collector, which is started and cancelled with
    /// <c>RemexConnectionService</c>, while the socket that carries this field is owned by
    /// <c>RemexClientManager</c> and outlives it. Socket up with the service down means the host routes
    /// a question nothing is listening for, and it dies on the host's clean-deny timeout instead of
    /// being answered on the PC. That is a prompt lost, not a grant leaked — the safe direction — but it
    /// is the window an on-device test should be looking for (RemEx-0p1q).
    /// </para>
    /// <para>
    /// **STAMPED ON EVERY MESSAGE, NOT ONCE AT CONNECT.** The host keeps this in a per-session registry
    /// entry that is born fresh with each connection, so a single announcement would be lost by any
    /// reconnect — and the failure would be silent and intermittent: consent would simply start
    /// appearing on the PC again. Repeating it is idempotent on the host side (a plain field write) and
    /// costs ~48 bytes on a JSON control message.
    /// </para>
    /// <para>
    /// <c>SupportsRoutines</c> (RemEx-pp0rt.3) is true for the same same-APK reason: this <c>.so</c>
    /// carries the <c>routine_</c> prefix forward in <c>AndroidNativeExports.OnNativeMessageReceived</c>,
    /// and the Kotlin build it ships with implements <c>RemexCallback.onRoutineMessage</c> (the
    /// callback registration is all-or-nothing, so the two cannot be half present).
    /// </para>
    /// <para>
    /// <c>SupportsPhoneScreen</c> (RemEx-lycq5) is true for the same same-APK reason: this <c>.so</c> carries the
    /// <c>phone_screen_</c> prefix forward, and the Kotlin build it ships with implements
    /// <c>RemexCallback.onPhoneScreenMessage</c> and the <c>/ws/phone-screen</c> uplink.
    /// </para>
    /// </remarks>
    public static ClientCapabilities BuildCapabilities { get; } = new()
    {
        SupportsConsentPrompt = true,
        SupportsRoutines = true,
        SupportsPhoneScreen = true,
        RoutineSchemaVersion = Remex.Core.Routines.RoutineSchema.CurrentVersion,
    };

    /// <summary>
    /// Applies the identity and capability fields every outbound message must carry.
    /// </summary>
    /// <remarks>
    /// Extracted so it can be tested: the send paths themselves need a live socket, and "does the host
    /// ever learn this client can render a prompt" is otherwise only answerable on a device.
    /// </remarks>
    public static RemexMessage StampOutbound(RemexMessage message, string? clientId) =>
        // Ensure we satisfy Host protocol version and identity checks.
        // RemexMessage defaults to version 2, but we set it explicitly here
        // to be safe under NativeAOT serialization rules.
        message with
        {
            ProtocolVersion = 2,
            ClientId = clientId,
            ClientCapabilities = BuildCapabilities,
        };

    public async Task SendMessageAsync(RemexMessage message, CancellationToken ct = default)
    {
        if (_webSocket == null || _webSocket.State != WebSocketState.Open) return;

        var outgoing = StampOutbound(message, _clientId);

        var bytes = RemexJson.SerializeToUtf8Bytes(outgoing, RemexJsonSerializerContext.Relaxed.RemexMessage);

        await _sendGate.WaitAsync(ct);
        try
        {
            // Re-check inside the gate — we may have been closed while waiting.
            var socket = _webSocket;
            if (socket == null || socket.State != WebSocketState.Open) return;
            // Bounded (perf audit P0-12): the outbound queue calls this with no token, so on a
            // half-open socket an unbounded send parked the queue — and, holding the gate, every
            // command behind it — until the OS dropped TCP. On expiry the socket is aborted, which
            // fails the receive loop and raises ConnectionStateChanged(false) for the reconnect.
            await SocketLiveness.SendOrAbortAsync(socket, new ArraySegment<byte>(bytes), WebSocketMessageType.Text, ct);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    /// <summary>
    /// Sends on a SPECIFIC socket instead of the current <see cref="_webSocket"/> field. Used for the
    /// reconnect proof so it can only ever go out on the exact connection whose challenge it answers.
    /// If that socket was replaced out from under us — e.g. the phone is dual-homed on LAN + Tailscale
    /// and the client manager re-pointed to a different address — the state check drops the send rather
    /// than leaking a proof (computed for this challenge's nonce) onto the new connection, whose host
    /// loop issued a DIFFERENT nonce and would reject it, leaving the connection stuck unpaired. (RemEx-060g)
    /// </summary>
    private async Task SendMessageOnSocketAsync(RemexMessage message, ClientWebSocket? targetSocket, CancellationToken ct = default)
    {
        if (targetSocket is null || targetSocket.State != WebSocketState.Open) return;

        var outgoing = StampOutbound(message, _clientId);

        var bytes = RemexJson.SerializeToUtf8Bytes(outgoing, RemexJsonSerializerContext.Relaxed.RemexMessage);

        await _sendGate.WaitAsync(ct);
        try
        {
            // Re-check the SAME captured socket inside the gate — never fall back to _webSocket.
            if (targetSocket.State != WebSocketState.Open) return;
            await SocketLiveness.SendOrAbortAsync(targetSocket, new ArraySegment<byte>(bytes), WebSocketMessageType.Text, ct);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(1024 * 32);
        // Perf audit P3-2: created only when a message actually spans more than one frame - nearly
        // all do not, and those are parsed straight out of the rented buffer (RemEx-tfi6) - but ONE
        // instance is now reused across every multi-fragment message in this loop's lifetime instead
        // of a fresh MemoryStream (and LOH allocation, past ~85KB) per occurrence. Safe to reuse
        // because RemexJson.Deserialize below is synchronous and fully materializes its parsed
        // result before the next iteration ever touches this stream again - nothing raw from it
        // escapes the iteration the way P3-1's desktop-frame bytes do (those cross an async JNI
        // hand-off and must stay independently owned; this one never leaves managed, synchronous
        // code). Disposed once, in the outer finally, not per iteration.
        System.IO.MemoryStream? accumulator = null;
        try
        {
            while (!ct.IsCancellationRequested && _webSocket?.State == WebSocketState.Open)
            {
                // Per-ITERATION signal for "did this particular message span more than one
                // fragment" - accumulator itself now persists (reset, not recreated) across
                // iterations, so its nullness can no longer answer that question the way it used to.
                var usedAccumulator = false;
                WebSocketReceiveResult result;
                do
                {
                    result = await _webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        // The host closed the connection: report the drop and leave. NOT
                        // DisconnectAsync — it awaits _receiveLoopTask, which is this very loop,
                        // so calling it from here awaited itself forever: false never fired, and
                        // every later ConnectAsync hung on the same stuck task. Teardown of the
                        // socket happens in the next ConnectAsync/DisconnectAsync, called from
                        // outside the loop, where awaiting the (now finished) task is correct.
                        JniHelper.AndroidLogE("RemexNative", $"Host closed the connection ({result.CloseStatus}); reporting disconnect.");
                        ConnectionStateChanged?.Invoke(false);
                        return;
                    }

                    if (result.EndOfMessage && !usedAccumulator)
                        break;

                    if (!usedAccumulator)
                    {
                        accumulator ??= new System.IO.MemoryStream(buffer.Length * 2);
                        accumulator.SetLength(0);
                        usedAccumulator = true;
                    }
                    accumulator!.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Text)
                {
                    // GetBuffer rather than ToArray: the accumulator already holds exactly these
                    // bytes contiguously, and the copy was pure waste. Both spans stay valid for
                    // the whole of Deserialize, which is synchronous and materializes its result.
                    var utf8 = !usedAccumulator
                        ? new ReadOnlySpan<byte>(buffer, 0, result.Count)
                        : new ReadOnlySpan<byte>(accumulator!.GetBuffer(), 0, (int)accumulator.Length);
                    var msg = RemexJson.Deserialize(utf8, RemexJsonSerializerContext.Default.RemexMessage);
                    if (msg != null) HandleMessage(msg);
                }

                // Review round 1 MEDIUM: reusing the accumulator means an unusually large message
                // (media artwork base64, a big launcher-icon sync) leaves its capacity resident for
                // the rest of the connection instead of being freed per-message like before this fix.
                // Drop it and let the next multi-fragment message rebuild one at its own size, rather
                // than trading "an allocation per large message" for "one allocation held forever".
                const int MaxRetainedAccumulatorCapacity = 1024 * 1024;
                if (usedAccumulator && accumulator!.Capacity > MaxRetainedAccumulatorCapacity)
                {
                    accumulator.Dispose();
                    accumulator = null;
                }
            }

            // Left the loop without being told to: the socket stopped being Open between two messages
            // (aborted by the keep-alive or a send deadline — perf audit P0-12). That is a drop, and
            // without this nothing would report it: the reconnect heartbeat waits on this event.
            if (!ct.IsCancellationRequested)
            {
                JniHelper.AndroidLogE("RemexNative", $"Receive loop ended with the socket {_webSocket?.State}; reporting disconnect.");
                ConnectionStateChanged?.Invoke(false);
            }
        }
        // ONLY OUR OWN cancellation is a quiet exit (DisconnectAsync, or ConnectAsync replacing this
        // socket). An aborted socket ALSO fails ReceiveAsync with OperationCanceledException — the
        // framework's way of saying "Aborted" — and that is a dropped connection, not a shutdown. It
        // used to be swallowed here, so a keep-alive timeout, a send deadline, or a command's own 10 s
        // budget cancelling its send (which aborts the socket) left the UI connected to a dead socket
        // and the heartbeat never reconnected. (perf audit P0-12)
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { /* cancellation is how this wait normally ends */ }
        catch (Exception ex)
        {
            JniHelper.AndroidLogE("RemexNative", $"Receive loop failed ({ex.GetType().Name}: {ex.Message}); reporting disconnect.");
            ConnectionStateChanged?.Invoke(false);
        }
        finally
        {
            // Cleared, not just released: this buffer carries pairing material and file bytes, and
            // ArrayPool.Shared is process-wide, so an uncleared return hands those to the next renter.
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            accumulator?.Dispose();
        }
    }

    private void HandleMessage(RemexMessage msg)
    {
        switch (msg.Type)
        {
            case MessageTypes.Telemetry when msg.Telemetry != null:
                TelemetryReceived?.Invoke(msg.Telemetry);
                break;

            case MessageTypes.Pong when msg.Timestamp is { } sentTicks:
                // THE CASE THAT DID NOT EXIST (RemEx-s2ksi). The ping stamps DateTime.UtcNow.Ticks
                // and the host echoes it back with a comment saying it is echoing for a consumer -
                // and there was no consumer, so the round trip the stamp was put there for was never
                // computed. Nothing else on the wire measures latency.
                //
                // Both ends of this subtraction come from the SAME machine's wall clock, so an NTP
                // correction landing between send and receive corrupts exactly this sample and can
                // make it negative. RoundTripTracker refuses those rather than averaging them in.
                _roundTrip.Observe((DateTime.UtcNow.Ticks - sentTicks) / (double)TimeSpan.TicksPerMillisecond);
                break;

            case MessageTypes.LauncherSync when msg.LauncherEntries != null:
                LauncherEntriesReceived?.Invoke(msg.LauncherEntries);
                break;

            case MessageTypes.ProcessListSync when msg.ProcessList != null:
                ProcessListReceived?.Invoke(msg.ProcessList);
                break;

            case MessageTypes.ReconnectChallenge when msg.ReconnectChallenge is not null:
                // PAIR-1: the host issued a proof-of-possession challenge. Answer with
                // HMAC-SHA256(reconnectSecret, nonce). Done off the receive loop so we never
                // block message processing on the outbound send gate.
                RespondToReconnectChallenge(msg.ReconnectChallenge, _webSocket);
                break;

            case MessageTypes.ReconnectResult when msg.ReconnectResult is { Success: true }:
                // PAIR-1 ack: the proof verified host-side. This is the "paired" edge the phone
                // gates theme_sync on; the WebSocket open is not, because the challenge has not
                // even been issued yet at that point.
                Authenticated?.Invoke();
                break;

            case MessageTypes.CommandResponse:
            {
                var target = ResolveCommandTarget(msg.CorrelationId, _pendingCommands.Keys);

                if (target is not null && _pendingCommands.TryRemove(target, out var matchedTcs))
                {
                    matchedTcs.TrySetResult(
                        new CommandResponse(msg.CommandSuccess ?? false, msg.CommandMessage ?? "", msg.ErrorText));
                }

                break;
            }
        }

        MessageReceived?.Invoke(msg);
    }

    /// <summary>
    /// Which pending command a <c>command_response</c> belongs to, or null when it cannot be said.
    /// </summary>
    /// <param name="correlationId">The id the host echoed, or null if it echoed none.</param>
    /// <param name="pendingIds">The ids currently awaiting a response.</param>
    /// <remarks>
    /// <para>
    /// **THE FALLBACK THIS REPLACES RESOLVED THE FIRST PENDING COMMAND, AND ITS OWN COMMENT SAID IT
    /// WAS WRONG** — "best-effort and incorrect under concurrency". Two commands in flight at once,
    /// which is ordinary (a widget action landing while a task-manager kill is running), could have
    /// their answers swapped: the kill would report the widget's result and vice versa. A wrong
    /// answer delivered confidently is worse than no answer, because the caller acts on it.
    /// </para>
    /// <para>
    /// **UNCORRELATED WITH EXACTLY ONE PENDING IS STILL SAFE**, and that is deliberately kept. There
    /// is nothing to confuse it with, and it is what an older host that never echoed the id produces
    /// in the ordinary sequential case — dropping it would break those hosts for no gain. The rule
    /// removes the AMBIGUOUS case only.
    /// </para>
    /// <para>
    /// **AN UNATTRIBUTABLE RESPONSE IS DROPPED, NOT BROADCAST.** Failing every pending command would
    /// be a guess in the other direction: some of them may still receive a correctly correlated
    /// answer, and cancelling those would invent a failure. Dropping leaves the existing per-command
    /// timeout to report honestly that nothing came back.
    /// </para>
    /// </remarks>
    internal static string? ResolveCommandTarget(string? correlationId, ICollection<string> pendingIds)
    {
        if (correlationId is not null) return correlationId;
        if (pendingIds is null || pendingIds.Count != 1) return null;

        foreach (var id in pendingIds) return id;
        return null;
    }

    /// <summary>
    /// PAIR-1: answers a host reconnect challenge by sending HMAC-SHA256(reconnectSecret, nonce).
    /// If we hold no reconnect secret (never paired, or paired before this client version) we cannot
    /// answer; the host will then require a fresh pairing. Runs off the receive loop.
    /// </summary>
    private void RespondToReconnectChallenge(ReconnectChallenge challenge, ClientWebSocket? challengeSocket)
    {
        var secretBase64 = _reconnectSecretBase64;
        if (string.IsNullOrWhiteSpace(secretBase64))
        {
            JniHelper.AndroidLogE("RemexNative", "Reconnect challenge received but no reconnect secret is stored — re-pairing required.");
            return;
        }

        _ = Task.Run(async () =>
        {
            byte[]? secret = null;
            byte[]? nonce = null;
            try
            {
                secret = Convert.FromBase64String(secretBase64);
                nonce = Convert.FromBase64String(challenge.NonceBase64);

                var proof = HMACSHA256.HashData(secret, nonce);
                var message = new RemexMessage
                {
                    Type = MessageTypes.ReconnectProof,
                    ProtocolVersion = 2,
                    ClientId = _clientId,
                    ReconnectProof = new ReconnectProof
                    {
                        ProofHmacBase64 = Convert.ToBase64String(proof),
                        ClientId = _clientId,
                    },
                };

                await SendMessageOnSocketAsync(message, challengeSocket);
                JniHelper.AndroidLogE("RemexNative", "Sent reconnect proof in response to host challenge.");
            }
            catch (Exception ex)
            {
                JniHelper.AndroidLogE("RemexNative", $"Failed to answer reconnect challenge: {ex.Message}");
            }
            finally
            {
                if (secret != null) CryptographicOperations.ZeroMemory(secret);
            }
        });
    }

    /// <summary>
    /// Async disposal — preferred call site.  Awaits a clean WebSocket close before
    /// releasing resources.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
    }

    /// <summary>
    /// Synchronous disposal forwarded to <see cref="DisposeAsync"/>.  Callers that
    /// hold a reference inside an async context should prefer <c>await using</c> to
    /// avoid blocking the calling thread.
    /// </summary>
    public void Dispose()
    {
        // Fire-and-forget on the thread-pool so we don't block the caller's thread.
        // The underlying DisconnectAsync gracefully closes the WebSocket;
        // resources are cleaned up regardless of whether the await completes.
        _ = Task.Run(async () =>
        {
            try { await DisconnectAsync(); }
            catch { /* best-effort — already disconnecting */ }
        });
    }
}
