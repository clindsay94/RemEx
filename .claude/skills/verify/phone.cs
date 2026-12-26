#:project ../../../remex.core/remex.core.csproj
#:property PublishAot=false

// Stands in for the Android app. It drives the network code the phone ships (remex.core/Native), so a
// protocol change is exercised rather than re-implemented. Usage is in SKILL.md next to this file.

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Remex.Core;
using Remex.Core.Messages;
using Remex.Core.Models;
using Remex.Core.Models.IPC;
using Remex.Core.Native;

const int port = RemexConstants.DefaultPort;
var dir = Environment.GetEnvironmentVariable("REMEX_VERIFY") ?? "/tmp/remex-verify";
var pairingFile = Path.Combine(dir, "phone.txt");
var pinFile = Path.Combine(dir, "pin");
var host = Environment.GetEnvironmentVariable("REMEX_HOST") ?? LanAddress();

var rest = args.ToList();
var unpaired = rest.Remove("--unpaired");
var full = rest.Remove("--full");

switch (rest)
{
    case ["pair", ..]:
        return await PairAsync();
    case ["send", var json, ..]:
        return await SendAsync(json, rest.Count > 2 ? rest[2] : null);
    case ["command", var verb, ..]:
        return await CommandAsync(verb, rest.Skip(2));
    case ["desktop", var file]:
        return await DesktopAsync(file);
    case ["download", var root, var path, var file]:
        return await TransferAsync(FileTransferModes.Download, root, path, file);
    case ["upload", var file, var root, var path]:
        return await TransferAsync(FileTransferModes.Upload, root, path, file);
    default:
        Console.Error.WriteLine("usage: phone pair | send <json> [reply-type] | command <VERB> [Key=Value ...] | desktop <out.jpg> | download <root-id> <path> <out> | upload <file> <root-id> <path>   [--unpaired] [--full]");
        return 2;
}

async Task<int> PairAsync()
{
    Directory.CreateDirectory(dir);
    File.Delete(pinFile);
    using var ws = new ClientWebSocket();
    // The app also accepts any certificate here: the PIN is what proves the PC.
    ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
    await ws.ConnectAsync(new Uri($"wss://{host}:{port}{RemexConstants.WebSocketPath}"), timeout.Token);

    var clientId = Guid.NewGuid().ToString("N");
    var client = new PairingClient(ws, m => Console.WriteLine($"  {m}")) { ClientId = clientId };
    if (await client.StartPairingAsync("Verify phone", "0.0-verify", timeout.Token) is not { } answer)
    {
        Console.WriteLine($"REFUSED: {client.LastFailure}, blocked for {client.LastBlockSeconds}s");
        return 1;
    }

    Console.WriteLine($"WAITING FOR PIN: read it off the PC window, then write it to {pinFile}");
    while (!File.Exists(pinFile) || new FileInfo(pinFile).Length < 6) await Task.Delay(200, timeout.Token);
    var pin = File.ReadAllText(pinFile).Trim();
    File.Delete(pinFile);

    if (!await client.CompletePairingAsync(pin, answer, timeout.Token))
    {
        Console.WriteLine($"PAIRING FAILED: {client.LastFailure}, blocked for {client.LastBlockSeconds}s");
        return 1;
    }

    File.WriteAllLines(pairingFile, [clientId, answer.CertificateSpkiHashBase64, client.LastReconnectSecretBase64!]);
    Console.WriteLine($"PAIRED with {answer.HostName} at {host}");
    return 0;
}

async Task<int> SendAsync(string json, string? replyType)
{
    var message = MessageSerializer.Deserialize(Encoding.UTF8.GetBytes(json))
        ?? throw new ArgumentException("That is not a RemexMessage.");
    var expected = replyType ?? message.Type.Replace("_request", "_response");
    var (client, replies) = await ConnectAsync();
    await using var _ = client;
    await client.SendMessageAsync(message);
    return await PrintUntilAsync(replies, expected);
}

async Task<int> CommandAsync(string verb, IEnumerable<string> pairs)
{
    var parameters = pairs.Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
    var (client, _) = await ConnectAsync();
    await using var __ = client;
    var result = await client.SendCommandAsync(new CommandRequest(verb, parameters));
    Console.WriteLine($"{(result.Success ? "OK" : "REFUSED")}: {result.Message} {result.ErrorDetails}");
    return result.Success ? 0 : 1;
}

async Task<int> DesktopAsync(string file)
{
    var (clientId, spki, secret) = await PairingAsync();
    using var client = RemexDesktopClient.Current;
    var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    var frames = 0;
    client.ErrorReceived += e => done.TrySetResult($"REFUSED: {e}");
    client.FrameReceived += frame =>
    {
        // The first frames can predate the first repaint, so keep the tenth.
        if (Interlocked.Increment(ref frames) != 10) return;
        var start = frame.AsSpan().IndexOf([(byte)0xFF, (byte)0xD8]);
        File.WriteAllBytes(file, start < 0 ? frame : frame[start..]);
        done.TrySetResult($"OK: frame 10 saved to {file} ({frame.Length} bytes)");
    };
    var config = new DesktopConfig { Codec = DesktopCodecKind.Mjpeg, Quality = 80, Scale = 1.0, TargetFps = 30 };
    try
    {
        await client.StartStreamAsync(host, port, config, clientId, spki, reconnectSecretBase64: secret);
        Console.WriteLine(await done.Task.WaitAsync(TimeSpan.FromSeconds(20)));
    }
    catch (Exception ex)
    {
        Console.WriteLine($"NO PICTURE after {frames} frame(s): {ex.Message}");
        return 1;
    }

    return done.Task.Result.StartsWith("OK") ? 0 : 1;
}

// The app's own transfer engine is Kotlin, so unlike the rest this part follows the protocol by hand.
async Task<int> TransferAsync(string mode, string root, string path, string file)
{
    var upload = mode == FileTransferModes.Upload;
    var bytes = upload ? await File.ReadAllBytesAsync(file) : [];
    if (bytes.Length > FileTransferLimits.MaxUnackedBytes)
        throw new ArgumentException($"Upload at most {FileTransferLimits.MaxUnackedBytes} bytes: this stand-in does not wait for acks.");

    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    using var files = await OpenFilesChannelAsync(timeout.Token);
    if (files is null) return 1;
    var (client, replies) = await ConnectAsync();
    await using var _ = client;

    var id = Guid.NewGuid().ToString("N");
    var split = path.LastIndexOf('/');
    var name = path[(split + 1)..];
    await client.SendMessageAsync(new RemexMessage
    {
        Type = MessageTypes.FileTransferOffer,
        ProtocolVersion = ProtocolVersionPolicy.Current,
        FileTransferOffer = new FileTransferOffer
        {
            TransferId = id, Mode = mode, DestRoot = root, FileName = name, Size = bytes.Length,
            // A download names the whole file here, an upload only the folder.
            DestRelativePath = upload ? path[..Math.Max(split, 0)] : path,
        },
    });
    var ready = (await NextAsync(replies, MessageTypes.FileTransferReady, timeout.Token)).FileTransferReady!;
    if (!ready.Accepted)
    {
        Console.WriteLine($"REFUSED: {ready.DeclineReason}");
        return 1;
    }

    if (upload)
    {
        for (var at = 0; at < bytes.Length; at += FileTransferLimits.DataPayloadBytes)
        {
            var part = bytes.AsMemory(at, Math.Min(FileTransferLimits.DataPayloadBytes, bytes.Length - at));
            await files.SendAsync(FileFrameCodec.Wrap(new FileFrameEnvelope
            {
                Kind = FileFrameKinds.Data, TransferId = id, Offset = at, Length = part.Length, Final = at + part.Length == bytes.Length,
            }, part.Span), WebSocketMessageType.Binary, true, timeout.Token);
        }

        await client.SendMessageAsync(new RemexMessage
        {
            Type = MessageTypes.FileTransferComplete,
            ProtocolVersion = ProtocolVersionPolicy.Current,
            FileTransferComplete = new FileTransferComplete { TransferId = id, Sha256Base64 = Convert.ToBase64String(SHA256.HashData(bytes)) },
        });
        var result = (await NextAsync(replies, MessageTypes.FileTransferResult, timeout.Token)).FileTransferResult!;
        Console.WriteLine(result.Verified ? $"OK: uploaded {bytes.Length} bytes, checksum verified by the PC" : $"FAILED: {result.Error}");
        return result.Verified ? 0 : 1;
    }

    using var received = new MemoryStream();
    var final = false;
    while (!final)
    {
        if (await ReadFrameAsync(files, timeout.Token) is not { } raw || !FileFrameCodec.TryRead(raw, out var frame, out ReadOnlyMemory<byte> payload))
        {
            Console.WriteLine($"FAILED: the file channel closed after {received.Length} bytes");
            return 1;
        }

        if (frame!.Kind == FileFrameKinds.Error)
        {
            Console.WriteLine($"FAILED: {frame.Error}");
            return 1;
        }

        received.Write(payload.Span);
        final = frame.Final;
        await files.SendAsync(FileFrameCodec.Wrap(new FileFrameEnvelope
        {
            Kind = FileFrameKinds.Ack, TransferId = id, CommittedOffset = received.Length,
        }, []), WebSocketMessageType.Binary, true, timeout.Token);
    }

    var complete = (await NextAsync(replies, MessageTypes.FileTransferComplete, timeout.Token)).FileTransferComplete!;
    var matches = Convert.ToBase64String(SHA256.HashData(received.ToArray())) == complete.Sha256Base64;
    await File.WriteAllBytesAsync(file, received.ToArray());
    Console.WriteLine($"{(matches ? "OK" : "FAILED")}: downloaded {received.Length} bytes to {file}, checksum {(matches ? "matches" : "DIFFERS")}");
    return matches ? 0 : 1;
}

async Task<ClientWebSocket?> OpenFilesChannelAsync(CancellationToken ct)
{
    var (clientId, _, secret) = await PairingAsync();
    var ws = new ClientWebSocket();
    ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
    try
    {
        await ws.ConnectAsync(new Uri($"wss://{host}:{port}/ws/files?clientId={clientId}&protocolVersion={ProtocolVersionPolicy.Current}"), ct);
    }
    catch (WebSocketException ex)
    {
        Console.WriteLine($"REFUSED: {ex.Message}");
        ws.Dispose();
        return null;
    }

    var challenge = MessageSerializer.Deserialize((await ReadFrameAsync(ws, ct))!)!.ReconnectChallenge!;
    var proof = HMACSHA256.HashData(Convert.FromBase64String(secret!), Convert.FromBase64String(challenge.NonceBase64));
    await ws.SendAsync(MessageSerializer.Serialize(new RemexMessage
    {
        Type = MessageTypes.ReconnectProof,
        ProtocolVersion = ProtocolVersionPolicy.Current,
        ClientId = clientId,
        ReconnectProof = new ReconnectProof { ClientId = clientId, ProofHmacBase64 = Convert.ToBase64String(proof) },
    }), WebSocketMessageType.Text, true, ct);
    return ws;
}

static async Task<byte[]?> ReadFrameAsync(WebSocket ws, CancellationToken ct)
{
    using var whole = new MemoryStream();
    var buffer = new byte[64 * 1024];
    while (true)
    {
        var part = await ws.ReceiveAsync(buffer.AsMemory(), ct);
        if (part.MessageType == WebSocketMessageType.Close) return null;
        whole.Write(buffer, 0, part.Count);
        if (part.EndOfMessage) return whole.ToArray();
    }
}

static async Task<RemexMessage> NextAsync(ChannelReader<RemexMessage> replies, string type, CancellationToken ct)
{
    await foreach (var reply in replies.ReadAllAsync(ct))
        if (reply.Type == type) return reply;
    throw new IOException($"The connection closed before a {type} arrived.");
}

async Task<(RemexNativeClient, ChannelReader<RemexMessage>)> ConnectAsync()
{
    var (clientId, spki, secret) = await PairingAsync();
    var client = RemexNativeClient.Current;
    var replies = Channel.CreateUnbounded<RemexMessage>();
    var authenticated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    client.MessageReceived += m => replies.Writer.TryWrite(m);
    client.Authenticated += () => authenticated.TrySetResult();
    await client.ConnectAsync(host, port, spki, clientId, secret);
    // Only now: connecting first resets the old socket, which reports a disconnect of its own.
    client.ConnectionStateChanged += up => { if (!up) replies.Writer.TryComplete(); };
    if (secret is not null) await authenticated.Task.WaitAsync(TimeSpan.FromSeconds(10));
    return (client, replies.Reader);
}

async Task<(string ClientId, string Spki, string? Secret)> PairingAsync()
{
    if (!unpaired)
    {
        if (!File.Exists(pairingFile))
        {
            Console.Error.WriteLine("NOT PAIRED YET. Run `pc.sh pair` first.");
            Environment.Exit(1);
        }

        var saved = File.ReadAllLines(pairingFile);
        return (saved[0], saved[1], saved[2]);
    }

    using var http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true });
    using var qr = JsonDocument.Parse(await http.GetStringAsync($"https://{host}:{port}/pairing-qr"));
    return (Guid.NewGuid().ToString("N"), qr.RootElement.GetProperty("spkiHashBase64").GetString()!, null);
}

async Task<int> PrintUntilAsync(ChannelReader<RemexMessage> replies, string expected)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    var skipped = new SortedSet<string>();
    try
    {
        await foreach (var reply in replies.ReadAllAsync(timeout.Token))
        {
            var text = Encoding.UTF8.GetString(MessageSerializer.Serialize(reply));
            var refused = reply.Type == MessageTypes.CommandResponse && reply.CommandSuccess == false;
            if (reply.Type != expected && !refused)
            {
                skipped.Add(reply.Type);
                continue;
            }

            // File replies carry their refusal inside the payload.
            refused |= text.Contains("\"success\":false") || text.Contains("\"errorMessage\":\"");
            Console.WriteLine(full || text.Length <= 1500 ? text : $"{text[..1500]}... ({text.Length} characters, --full shows all)");
            return refused ? 1 : 0;
        }

        Console.WriteLine($"CONNECTION CLOSED before a {expected} arrived");
    }
    catch (OperationCanceledException)
    {
        Console.WriteLine($"NO REPLY: no {expected} within 15s. Received instead: {string.Join(", ", skipped)}");
    }

    return 1;
}

// A loopback connection is trusted without a PIN, so a stand-in for a phone has to use the LAN address.
static string LanAddress() =>
    NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Select(a => a.Address)
        .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))?.ToString()
    ?? throw new InvalidOperationException("No LAN address found. Set REMEX_HOST to this machine's own address.");
