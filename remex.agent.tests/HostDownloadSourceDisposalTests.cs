using System.Net.WebSockets;
using Microsoft.Extensions.Logging.Abstractions;
using Remex.Agent.Services.FileTransfer;
using Remex.Agent.Services.Security;
using Remex.Core.Models;
using Remex.Core.Services.FileTransfer;

namespace Remex.Agent.Tests;

/// <summary>
/// A phone-started download opens the PC file before the ready reply goes out. If the /ws drops in that
/// window the opened source must still be closed, or the elevated host keeps a share lock on the user's
/// file until a finalizer happens to run (RemEx-ctcxv.3).
/// </summary>
public sealed class HostDownloadSourceDisposalTests : IDisposable
{
    private const string ClientId = "paired-android-device";
    private const string RootId = "pinned-root";
    private const string FileName = "held.bin";

    private readonly string _baseTemp = Directory.CreateTempSubdirectory("remex-dlsrc-").FullName;
    private readonly string _filePath;

    public HostDownloadSourceDisposalTests()
    {
        _filePath = Path.Combine(_baseTemp, FileName);
        File.WriteAllBytes(_filePath, new byte[4096]);
    }

    public void Dispose()
    {
        try { Directory.Delete(_baseTemp, recursive: true); } catch (IOException) { }
    }

    [WindowsOnlyFact("FileShare locks are only enforced between handles on Windows")]
    public async Task TheSourceIsClosed_WhenTheReadySendThrows()
    {
        using var mgr = NewManager();
        using var channelCts = new CancellationTokenSource();
        var channelLoop = mgr.RunChannelAsync(ClientId, new IdleSocket(), channelCts.Token);
        try
        {
            var control = new ThrowingControlSocket(_filePath);
            await Assert.ThrowsAnyAsync<WebSocketException>(
                () => mgr.HandleOfferAsync(ClientId, DownloadOffer(), control, CancellationToken.None));

            Assert.True(control.SourceHeldAtSend, "the source was not open when the ready send failed");
            Assert.True(IsUnlocked(_filePath), "the download source was left open after the ready send failed");
        }
        finally
        {
            await channelCts.CancelAsync();
            await channelLoop;
        }
    }

    [WindowsOnlyFact("FileShare locks are only enforced between handles on Windows")]
    public async Task TheSourceIsClosed_WhenTheControlTokenIsCancelledBeforeTheStreamStarts()
    {
        using var mgr = NewManager();
        using var channelCts = new CancellationTokenSource();
        var channelLoop = mgr.RunChannelAsync(ClientId, new IdleSocket(), channelCts.Token);
        try
        {
            using var controlCts = new CancellationTokenSource();
            var control = new CancellingControlSocket(controlCts, _filePath);
            await mgr.HandleOfferAsync(ClientId, DownloadOffer(), control, controlCts.Token);
            Assert.True(control.SourceHeldAtSend, "the source was not open when the ready reply went out");

            // The streaming task disposes the source asynchronously, so give it a moment.
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!IsUnlocked(_filePath) && DateTime.UtcNow < deadline)
                await Task.Delay(25);

            Assert.True(IsUnlocked(_filePath), "the download source was left open after the control token was cancelled");
        }
        finally
        {
            await channelCts.CancelAsync();
            await channelLoop;
        }
    }

    private TransferSessionManager NewManager()
    {
        var files = new FileTransferService(
            NullLogger<FileTransferService>.Instance, Path.Combine(_baseTemp, "roots.json"));
        files.SeedRootsForTests([(RootId, "Pinned", _baseTemp, true, true, true, true, true)]);

        var registry = new PairedClientRegistry(
            NullLogger<PairedClientRegistry>.Instance, Path.Combine(_baseTemp, "paired_clients.json"));
        registry.RegisterClient(ClientId);
        var trust = new FileTrustService(
            NullLogger<FileTrustService>.Instance, registry,
            FileTrustServiceTests.ConnectedSession(ClientId),
            Path.Combine(_baseTemp, "file_transfer_trust.json"), TimeSpan.FromSeconds(5));

        var resolver = new SharedRootReadResolver(
            files, trust, new VolumeEnumerator(NullLogger<VolumeEnumerator>.Instance));
        return new TransferSessionManager(
            NullLogger<TransferSessionManager>.Instance, files, resolver, Path.Combine(_baseTemp, "staging"));
    }

    private static FileTransferOffer DownloadOffer() => new()
    {
        TransferId = Guid.NewGuid().ToString("N"),
        Mode = FileTransferModes.Download,
        DestRoot = RootId,
        DestRelativePath = FileName,
        FileName = FileName,
        Size = 4096,
    };

    private static bool IsUnlocked(string path)
    {
        try
        {
            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private abstract class StubSocket : WebSocket
    {
        public override WebSocketState State => WebSocketState.Open;
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override string? SubProtocol => null;
        public override void Abort() { }
        public override void Dispose() { }
        public override Task CloseAsync(WebSocketCloseStatus s, string? d, CancellationToken c) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus s, string? d, CancellationToken c) => Task.CompletedTask;
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> b, CancellationToken c)
            => throw new NotSupportedException("nothing here reads");
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool end, CancellationToken ct)
            => Task.CompletedTask;
    }

    /// <summary>The /ws/files side: registered and idle until the test ends it.</summary>
    private sealed class IdleSocket : StubSocket
    {
        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> b, CancellationToken c)
        {
            await Task.Delay(Timeout.Infinite, c);
            throw new OperationCanceledException(c);
        }
    }

    // Records whether the source was open when the reply went out, so a decline before the open
    // (which also ends with an unlocked file) cannot pass for the path these tests guard.
    private sealed class ThrowingControlSocket(string sourcePath) : StubSocket
    {
        private bool _sent;

        public bool SourceHeldAtSend { get; private set; }

        // Only the first send is the ready; the decline the host sends after it failed comes once the source is closed.
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool end, CancellationToken ct)
        {
            if (!_sent)
            {
                _sent = true;
                SourceHeldAtSend = !IsUnlocked(sourcePath);
            }
            throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely);
        }
    }

    /// <summary>Lets the ready reply through, then drops the connection, as a phone leaving Wi-Fi does.</summary>
    private sealed class CancellingControlSocket(CancellationTokenSource controlCts, string sourcePath) : StubSocket
    {
        public bool SourceHeldAtSend { get; private set; }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool end, CancellationToken ct)
        {
            if (end)
            {
                SourceHeldAtSend = !IsUnlocked(sourcePath);
                controlCts.Cancel();
            }
            return Task.CompletedTask;
        }
    }
}
