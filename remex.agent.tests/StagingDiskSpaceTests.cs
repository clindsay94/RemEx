using System.Net.WebSockets;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Remex.Agent.Services.FileTransfer;
using Remex.Agent.Services.Security;
using Remex.Core.Models;
using Remex.Core.Services.FileTransfer;

namespace Remex.Agent.Tests;

/// <summary>
/// Uploads stage on the system volume whatever their destination. An upload that will not fit is
/// declined before anything is staged, and a staged write that fails anyway ends that one transfer
/// with an Error frame instead of escaping the /ws/files loop and taking the channel down (RemEx-ctcxv.4).
/// </summary>
public sealed class StagingDiskSpaceTests : IDisposable
{
    private const string ClientId = "paired-android-device";

    private readonly DirectoryInfo _staging = Directory.CreateTempSubdirectory("remex-stg-");
    private readonly DirectoryInfo _dest = Directory.CreateTempSubdirectory("remex-dst-");

    public void Dispose()
    {
        try { _staging.Delete(true); } catch (IOException) { }
        try { _dest.Delete(true); } catch (IOException) { }
    }

    [Fact]
    public async Task AnUploadLargerThanTheFreeSpace_IsDeclinedBeforeAnythingIsStaged()
    {
        using var mgr = NewManager(freeBytes: _ => 1);
        var tid = Guid.NewGuid().ToString("N");

        var acceptance = await mgr.BeginReceiveAsync(ClientId, Offer(tid, 10 * 1024 * 1024), default);

        Assert.False(acceptance.Accepted);
        Assert.Contains("free disk space", acceptance.DeclineReason);
        Assert.False(File.Exists(Path.Combine(_staging.FullName, tid + ".remexpart")));
    }

    [Fact]
    public async Task AnUploadThatFits_OrAnUnreadableVolume_IsStillAccepted()
    {
        using var roomy = NewManager(freeBytes: _ => long.MaxValue);
        Assert.True((await roomy.BeginReceiveAsync(ClientId, Offer(Guid.NewGuid().ToString("N"), 4096), default)).Accepted);

        using var unknown = NewManager(freeBytes: _ => null);
        Assert.True((await unknown.BeginReceiveAsync(ClientId, Offer(Guid.NewGuid().ToString("N"), 4096), default)).Accepted);
    }

    private const long Margin = 64L * 1024 * 1024;

    [Fact]
    public async Task AFreshOffer_NeedsItsSizePlusTheMargin_ToTheByte()
    {
        const long size = 10_000;

        using var short1 = NewManager(freeBytes: _ => size + Margin - 1);
        Assert.False((await short1.BeginReceiveAsync(ClientId, Offer(Guid.NewGuid().ToString("N"), size), default)).Accepted);

        using var exact = NewManager(freeBytes: _ => size + Margin);
        Assert.True((await exact.BeginReceiveAsync(ClientId, Offer(Guid.NewGuid().ToString("N"), size), default)).Accepted);
    }

    [Fact]
    public async Task AResume_NeedsOnlyTheMissingBytesPlusTheMargin()
    {
        const long size = 1000;
        const int staged = 600;
        var tid = Guid.NewGuid().ToString("N");
        var partial = Path.Combine(_staging.FullName, tid + ".remexpart");

        using (var first = NewManager(freeBytes: _ => long.MaxValue))
        {
            Assert.True((await first.BeginReceiveAsync(ClientId, Offer(tid, size), default)).Accepted);
            await first.WriteChunkAsync(tid, 0, new byte[staged], default);
        }

        using (var oneShort = NewManager(freeBytes: _ => size - staged + Margin - 1))
        {
            Assert.False((await oneShort.BeginReceiveAsync(ClientId, Offer(tid, size, resume: true), default)).Accepted);
        }

        Assert.Equal(staged, new FileInfo(partial).Length);

        using var enough = NewManager(freeBytes: _ => size - staged + Margin);
        var acceptance = await enough.BeginReceiveAsync(ClientId, Offer(tid, size, resume: true), default);
        Assert.True(acceptance.Accepted);
        Assert.Equal(staged, acceptance.StartOffset);
    }

    [Fact]
    public async Task AFailedStagedWrite_EndsThatTransferWithAnErrorFrame_AndTheChannelKeepsGoing()
    {
        var failing = Guid.NewGuid().ToString("N");
        var healthy = Guid.NewGuid().ToString("N");
        using var mgr = NewManager(
            freeBytes: _ => long.MaxValue,
            openPartial: (path, mode) =>
            {
                var file = new FileStream(path, mode, FileAccess.Write, FileShare.None);
                return Path.GetFileNameWithoutExtension(path) == failing ? new DiskFullStream(file) : file;
            });

        Assert.True((await mgr.BeginReceiveAsync(ClientId, Offer(failing, 8), default)).Accepted);
        Assert.True((await mgr.BeginReceiveAsync(ClientId, Offer(healthy, 8), default)).Accepted);

        var ws = new ScriptedWebSocket();
        ws.Enqueue(DataFrame(failing, [1, 2, 3, 4]));
        ws.Enqueue(DataFrame(healthy, [5, 6, 7, 8]));

        await mgr.RunChannelAsync(ClientId, ws, default);

        var error = Assert.Single(ws.Sent, f => f.Kind == FileFrameKinds.Error);
        Assert.Equal(failing, error.TransferId);
        Assert.Equal("The PC could not save this file. Its disk may be full.", error.Error);
        Assert.DoesNotContain(_staging.FullName, error.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(_staging.FullName, failing + ".remexpart")), "the partial that hit the full disk must be deleted");
        Assert.False(File.Exists(Path.Combine(_staging.FullName, failing + ".manifest.json")), "the manifest of a cancelled receive must go too");

        // The frame after the failure was still read and written, so the channel did not end there.
        Assert.Equal(new byte[] { 5, 6, 7, 8 }, await File.ReadAllBytesAsync(Path.Combine(_staging.FullName, healthy + ".remexpart")));
    }

    private TransferSessionManager NewManager(
        Func<string, long?> freeBytes, Func<string, FileMode, Stream>? openPartial = null)
    {
        var files = new FakeFileTransferService(_dest.FullName);
        var resolver = new SharedRootReadResolver(
            files, new Mock<IFileTrustService>().Object, new VolumeEnumerator(NullLogger<VolumeEnumerator>.Instance));
        var logger = NullLogger<TransferSessionManager>.Instance;
        return openPartial is null
            ? new TransferSessionManager(logger, files, resolver, _staging.FullName) { StagingFreeBytesProbe = freeBytes }
            : new TransferSessionManager(logger, files, resolver, _staging.FullName)
            {
                StagingFreeBytesProbe = freeBytes,
                OpenStagedPartial = openPartial,
            };
    }

    private static FileTransferOffer Offer(string transferId, long size, bool resume = false) => new()
    {
        ResumeRequested = resume,
        TransferId = transferId,
        Mode = "upload",
        SourcePath = "/phone/DCIM/" + transferId,
        DestRoot = "root-a",
        FileName = "photo.bin",
        Size = size,
    };

    private static byte[] DataFrame(string transferId, byte[] chunk) =>
        FileFrameCodec.Wrap(
            new FileFrameEnvelope
            {
                Kind = FileFrameKinds.Data,
                TransferId = transferId,
                Offset = 0,
                Length = chunk.Length,
                Final = false,
            },
            chunk);

    private sealed class DiskFullStream(FileStream inner) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => true;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => throw DiskFull(inner.Name);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => ValueTask.FromException(DiskFull(inner.Name));

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        // ERROR_DISK_FULL, with the message a real FileStream write gives it, staging path included.
        private static IOException DiskFull(string path) =>
            new($"There is not enough space on the disk. : '{path}'", unchecked((int)0x80070070));
    }

    /// <summary>Replays queued binary messages, records what the host sends back, then reports Close.</summary>
    private sealed class ScriptedWebSocket : WebSocket
    {
        private readonly Queue<byte[]> _incoming = new();
        private WebSocketState _state = WebSocketState.Open;

        public List<FileFrameEnvelope> Sent { get; } = [];

        public void Enqueue(byte[] message) => _incoming.Enqueue(message);

        public override async ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> buffer, CancellationToken ct)
        {
            await Task.Yield();
            if (_incoming.Count == 0)
            {
                _state = WebSocketState.Closed;
                return new ValueWebSocketReceiveResult(0, WebSocketMessageType.Close, true);
            }

            var message = _incoming.Dequeue();
            message.CopyTo(buffer.Span);
            return new ValueWebSocketReceiveResult(message.Length, WebSocketMessageType.Binary, true);
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool end, CancellationToken ct)
        {
            if (FileFrameCodec.TryRead(new ReadOnlyMemory<byte>(buffer.ToArray()), out var envelope, out _) && envelope is not null)
                Sent.Add(envelope);
            return Task.CompletedTask;
        }

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => _state;
        public override string? SubProtocol => null;
        public override void Abort() => _state = WebSocketState.Aborted;
        public override Task CloseAsync(WebSocketCloseStatus s, string? d, CancellationToken ct) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus s, string? d, CancellationToken ct) => Task.CompletedTask;
        public override void Dispose() { }
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> b, CancellationToken ct) =>
            throw new NotSupportedException("the loop uses the Memory overload");
    }
}
