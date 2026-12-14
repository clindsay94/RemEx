using System.Net.WebSockets;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Remex.Agent.Handlers;
using Remex.Agent.Services;
using Remex.Agent.Services.Media;
using Remex.Agent.Services.Security;
using Remex.Core.Messages;
using Remex.Core.Models;
using Remex.Core.Services;
using Remex.Core.Services.FileTransfer;
using Xunit;

namespace Remex.Agent.Tests;

// RemEx-ctcxv.6: a long hash or search must not hold the /ws reader loop, or the phone's keep-alive (no Pong
// within 20 s) aborts the whole control socket. Driven through the real receive loop, like PingPongInputOffloadTests.
public class FileRequestDetachmentTests
{
    private const string RootId = "root-1";

    [Fact]
    public async Task APing_IsAnswered_WhileAnEarlierHashIsStillRunning()
    {
        var files = NewFiles();
        var hashStarted = new TaskCompletionSource();
        files.Setup(f => f.ComputeSha256Async(RootId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                hashStarted.TrySetResult();
                return new TaskCompletionSource<string>().Task;
            });

        var socket = new ScriptedWebSocket(Hash("h1"), Ping());

        await RunAsync(socket, files.Object, async () =>
        {
            await hashStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(await WaitUntilAsync(() => socket.HasSent(MessageTypes.Pong), TimeSpan.FromSeconds(3)),
                "the Pong queued behind a pending hash must not wait for it");
        });
    }

    [Fact]
    public async Task APing_IsAnswered_WhileAnEarlierSearchWalkBlocksItsThread()
    {
        var files = NewFiles();
        var searchStarted = new SemaphoreSlim(0);
        var releaseSearch = new SemaphoreSlim(0);
        // SearchCore walks the tree synchronously and returns Task.FromResult, so the fake blocks the same way.
        files.Setup(f => f.SearchAsync(RootId, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                searchStarted.Release();
                releaseSearch.Wait(TimeSpan.FromSeconds(30));
                return Task.FromResult<IReadOnlyList<FileSearchEntry>>([]);
            });

        var socket = new ScriptedWebSocket(Search("s1"), Ping());

        try
        {
            await RunAsync(socket, files.Object, async () =>
            {
                Assert.True(await searchStarted.WaitAsync(TimeSpan.FromSeconds(10)), "the search must have started");
                Assert.True(await WaitUntilAsync(() => socket.HasSent(MessageTypes.Pong), TimeSpan.FromSeconds(3)),
                    "the Pong queued behind a blocking search walk must not wait for it");
            });
        }
        finally
        {
            releaseSearch.Release();
        }
    }

    [Fact]
    public async Task ANewSearch_CancelsThePreviousOneOnTheSameConnection()
    {
        var files = NewFiles();
        var firstToken = new TaskCompletionSource<CancellationToken>();
        files.Setup(f => f.SearchAsync(RootId, It.IsAny<string>(), "first", It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns<string, string, string, int, CancellationToken>((_, _, _, _, ct) =>
            {
                firstToken.TrySetResult(ct);
                ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
                ct.ThrowIfCancellationRequested();
                return Task.FromResult<IReadOnlyList<FileSearchEntry>>([]);
            });
        files.Setup(f => f.SearchAsync(RootId, It.IsAny<string>(), "second", It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<IReadOnlyList<FileSearchEntry>>([]));

        var socket = new ScriptedWebSocket(Search("s1", "first"), Search("s2", "second"));

        await RunAsync(socket, files.Object, async () =>
        {
            var token = await firstToken.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(await WaitUntilAsync(() => token.IsCancellationRequested, TimeSpan.FromSeconds(3)),
                "a new search must cancel the walk it supersedes");
            Assert.True(await WaitUntilAsync(
                    () => socket.SentOf(MessageTypes.FileSearchResponse).Any(m => m.FileSearchResponse?.RequestId == "s2"),
                    TimeSpan.FromSeconds(3)),
                "the superseding search must still be answered");
        });

        Assert.DoesNotContain(socket.SentOf(MessageTypes.FileSearchResponse), m => m.FileSearchResponse?.RequestId == "s1");
    }

    // ManagedWebSocket aborts the socket when a send's token is cancelled, so a supersede must cancel the walk only.
    [Fact]
    public async Task ASupersedingSearch_DoesNotCancelTheEarlierReplyStillBeingSent()
    {
        var files = NewFiles();
        files.Setup(f => f.SearchAsync(RootId, It.IsAny<string>(), "first", It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<IReadOnlyList<FileSearchEntry>>([]));
        var secondStarted = new TaskCompletionSource();
        files.Setup(f => f.SearchAsync(RootId, It.IsAny<string>(), "second", It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                secondStarted.TrySetResult();
                return Task.FromResult<IReadOnlyList<FileSearchEntry>>([]);
            });

        var firstReplyToken = new TaskCompletionSource<CancellationToken>();
        var releaseFirstReply = new TaskCompletionSource();
        var socket = new ScriptedWebSocket(Search("s1", "first"), Search("s2", "second"))
        {
            BeforeReceive = index => index == 1 ? firstReplyToken.Task : Task.CompletedTask,
            OnSend = (message, token) =>
            {
                if (message.FileSearchResponse?.RequestId != "s1") return Task.CompletedTask;
                firstReplyToken.TrySetResult(token);
                return releaseFirstReply.Task;
            },
        };

        try
        {
            await RunAsync(socket, files.Object, async () =>
            {
                var token = await firstReplyToken.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.False(token.IsCancellationRequested, "a new search must not cancel a reply already being written");

                releaseFirstReply.TrySetResult();
                Assert.True(await WaitUntilAsync(
                        () => socket.SentOf(MessageTypes.FileSearchResponse).Any(m => m.FileSearchResponse?.RequestId == "s2"),
                        TimeSpan.FromSeconds(3)),
                    "the superseding search must still be answered");
            });
        }
        finally
        {
            releaseFirstReply.TrySetResult();
        }
    }

    // A graceful close does not cancel the handler's token, so only the connection teardown can stop a
    // walk that is still running for a socket nobody reads any more.
    [Fact]
    public async Task ARunningSearch_IsCancelled_WhenItsConnectionCloses()
    {
        var files = NewFiles();
        var searchToken = new TaskCompletionSource<CancellationToken>();
        files.Setup(f => f.SearchAsync(RootId, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns<string, string, string, int, CancellationToken>((_, _, _, _, ct) =>
            {
                searchToken.TrySetResult(ct);
                ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
                ct.ThrowIfCancellationRequested();
                return Task.FromResult<IReadOnlyList<FileSearchEntry>>([]);
            });

        var close = new TaskCompletionSource();
        var socket = new ScriptedWebSocket(Search("s1")) { CloseWhen = close.Task };

        await RunAsync(socket, files.Object, async () =>
        {
            var token = await searchToken.Task.WaitAsync(TimeSpan.FromSeconds(10));
            close.TrySetResult();
            Assert.True(await WaitUntilAsync(() => token.IsCancellationRequested, TimeSpan.FromSeconds(3)),
                "closing the connection must cancel the search still running on it");
        });
    }

    private static async Task RunAsync(ScriptedWebSocket socket, IFileTransferService files, Func<Task> assertWhileOpen)
    {
        var handler = NewHandler(files);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var handleTask = Task.Run(() => handler.HandleAsync(
            socket, isLoopback: true, isTrustedForPinAutoFetch: false, remoteAddress: "127.0.0.1", cts.Token));

        try
        {
            await assertWhileOpen();
        }
        finally
        {
            cts.Cancel();
            try { await handleTask.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (OperationCanceledException) { }
            catch (TimeoutException) { }
            handler.Dispose();
        }
    }

    private static Mock<IFileTransferService> NewFiles()
    {
        var files = new Mock<IFileTransferService>();
        files.Setup(f => f.ListRootsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new FileSharedRoot { RootId = RootId, DisplayName = "Root" }]);
        return files;
    }

    private static RemexMessage Ping() => new() { Type = MessageTypes.Ping, Timestamp = 123 };

    private static RemexMessage Hash(string requestId) => new()
    {
        Type = MessageTypes.FileHashRequest,
        FileHashRequest = new FileHashRequest { RequestId = requestId, RootId = RootId, RelativePath = "big.iso" },
    };

    private static RemexMessage Search(string requestId, string query = "q") => new()
    {
        Type = MessageTypes.FileSearchRequest,
        FileSearchRequest = new FileSearchRequest
        {
            RequestId = requestId, RootId = RootId, RelativePath = string.Empty, Query = query, MaxResults = 50,
        },
    };

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            await Task.Delay(20);
        }

        return condition();
    }

    private static PingPongHandler NewHandler(IFileTransferService files) => new(
        NullLogger<PingPongHandler>.Instance,
        null!,
        Mock.Of<Remex.Core.Services.Command.ISystemCommandService>(),
        Mock.Of<Remex.Core.Services.Network.IWakeOnLanService>(),
        Mock.Of<ILauncherStorageService>(),
        Mock.Of<IAppLauncherService>(),
        Mock.Of<IProcessMonitorService>(),
        Mock.Of<IHostCapabilitiesProvider>(),
        Mock.Of<IInputSimulationService>(),
        null!,
        null!,
        NewFileTransferHandler(files),
        null!,
        null!,
        null!,
        new ClientSessionRegistry(),
        new PairedClientNameStore(NullLogger<PairedClientNameStore>.Instance,
            Path.Combine(Path.GetTempPath(), $"remex-names-{Guid.NewGuid():N}.json")),
        new PairedDeviceActivityStore(NullLogger<PairedDeviceActivityStore>.Instance,
            Path.Combine(Path.GetTempPath(), Path.GetRandomFileName())),
        new FakeHostClipboard(),
        Mock.Of<IMediaSessionMonitor>(),
        new Remex.Agent.Services.Theme.PhoneThemeSnapshotStore());

    private static FileTransferHandler NewFileTransferHandler(IFileTransferService files)
    {
        var trust = Mock.Of<IFileTrustService>();
        var volumes = new Remex.Agent.Services.FileTransfer.VolumeEnumerator(
            NullLogger<Remex.Agent.Services.FileTransfer.VolumeEnumerator>.Instance);
        return new FileTransferHandler(
            NullLogger<FileTransferHandler>.Instance, files, trust, volumes,
            new Remex.Agent.Services.FileTransfer.SharedRootReadResolver(files, trust, volumes));
    }

    /// <summary>Delivers the script, one message per receive, then stays open until the test cancels.</summary>
    private sealed class ScriptedWebSocket(params RemexMessage[] script) : WebSocket
    {
        private readonly List<RemexMessage> _sent = [];
        private int _next;

        /// <summary>Awaited before the script entry at the given index is delivered.</summary>
        public Func<int, Task>? BeforeReceive { get; init; }

        /// <summary>Awaited after a send is recorded, with the token the sender passed.</summary>
        public Func<RemexMessage, CancellationToken, Task>? OnSend { get; init; }

        /// <summary>When set, the peer closes the socket once the script is done and this completes.</summary>
        public Task? CloseWhen { get; init; }

        public bool HasSent(string type)
        {
            lock (_sent) return _sent.Any(m => m.Type == type);
        }

        public List<RemexMessage> SentOf(string type)
        {
            lock (_sent) return _sent.Where(m => m.Type == type).ToList();
        }

        public override async Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType t, bool e, CancellationToken c)
        {
            var message = MessageSerializer.Deserialize(buffer.AsSpan());
            if (message is null) return;

            lock (_sent) _sent.Add(message);
            if (OnSend is not null)
            {
                await OnSend(message, c);
            }
        }

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> b, CancellationToken c)
        {
            if (_next >= script.Length)
            {
                if (CloseWhen is not null)
                {
                    await CloseWhen.WaitAsync(c);
                    return new WebSocketReceiveResult(0, WebSocketMessageType.Close, true);
                }

                await Task.Delay(Timeout.Infinite, c);
            }

            if (BeforeReceive is not null)
            {
                await BeforeReceive(_next).WaitAsync(c);
            }

            var payload = MessageSerializer.Serialize(script[_next++]);
            payload.CopyTo(b.Array.AsSpan(b.Offset));
            return new WebSocketReceiveResult(payload.Length, WebSocketMessageType.Text, true);
        }

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => WebSocketState.Open;
        public override string? SubProtocol => null;
        public override void Abort() { }
        public override Task CloseAsync(WebSocketCloseStatus s, string? d, CancellationToken c) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus s, string? d, CancellationToken c) => Task.CompletedTask;
        public override void Dispose() { }
    }
}
