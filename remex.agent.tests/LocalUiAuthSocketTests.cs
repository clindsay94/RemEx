using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Remex.Agent.Services;
using Remex.Agent.Services.Security;
using Remex.Core.Messages;
using Remex.Core.Models;
using Remex.Core.Services;
using Remex.Desktop.Services;
using Remex.Desktop.Services.Launching;

namespace Remex.Agent.Tests;

/// <summary>
/// RemEx-irbcw: loopback alone is not the PC's own UI. Driven through the real map sites with a real
/// loopback RemoteIpAddress, since TestServer otherwise leaves it null.
/// </summary>
public sealed class LocalUiAuthSocketTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "remex-irbcw-" + Guid.NewGuid().ToString("N"));
    private readonly string _target;
    private readonly MemoryStorage _storage = new();
    private readonly List<ProcessStartInfo> _starts = [];

    public LocalUiAuthSocketTests()
    {
        Directory.CreateDirectory(_dir);
        _target = Path.Combine(_dir, "tool.exe");
        File.WriteAllText(_target, string.Empty);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private RemexHostFactory CreateFactory() => new RemexHostFactory().WithServices(services =>
    {
        services.AddSingleton<IStartupFilter>(new LoopbackAddressStartupFilter());
        services.AddSingleton<ILauncherStorageService>(_storage);
        services.AddSingleton<IAppLauncherService>(_ => new AppLauncherService(
            NullLogger<AppLauncherService>.Instance, _storage, new DecliningLauncher())
        {
            StandardStartOverride = _starts.Add,
        });
    });

    private static Task<WebSocket> ConnectAsync(RemexHostFactory factory, string pathAndQuery, string? token)
    {
        var client = factory.Server.CreateWebSocketClient();
        if (token is not null)
            client.ConfigureRequest = request => request.Headers[LocalUiAuth.HeaderName] = token;
        return client.ConnectAsync(new Uri("ws://localhost" + pathAndQuery), CancellationToken.None);
    }

    private AppEntry Entry(string name) => new(Guid.NewGuid(), name, _target, "#000000", null);

    private RemexMessage Add(AppEntry entry) => new()
    {
        Type = MessageTypes.LauncherAdd,
        LauncherEntry = entry,
        CorrelationId = "add",
    };

    private RemexMessage Launch() => new()
    {
        Type = MessageTypes.Command,
        CommandAction = "LaunchApp",
        CommandParameters = new() { ["TargetPath"] = _target },
        CorrelationId = "launch",
    };

    private static async Task<RemexMessage> ReceiveUntilAsync(WebSocket ws, Func<RemexMessage, bool> match)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (true)
        {
            var message = await MessageSerializer.ReceiveAsync(ws, budget.Token);
            Assert.NotNull(message);
            if (match(message)) return message;
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-the-token")]
    public async Task Ws_LoopbackWithoutTheToken_CanNeitherAddNorLaunch(string? token)
    {
        // Already on the list, so only the gate stands between this caller and a launch.
        var existing = Entry("existing");
        _storage.Entries.Add(existing);
        using var factory = CreateFactory();
        using var ws = await ConnectAsync(factory, "/ws", token);

        await MessageSerializer.SendAsync(ws, Add(Entry("planted")), CancellationToken.None);
        var addReply = await ReceiveUntilAsync(ws, m => m.CorrelationId == "add");
        await MessageSerializer.SendAsync(ws, Launch(), CancellationToken.None);
        var launchReply = await ReceiveUntilAsync(ws, m => m.CorrelationId == "launch");

        Assert.False(addReply.CommandSuccess);
        Assert.False(launchReply.CommandSuccess);
        Assert.Equal(existing, Assert.Single(_storage.Entries));
        Assert.Empty(_starts);
    }

    [Fact]
    public async Task Ws_TheLocalUi_CanAddAndLaunch()
    {
        using var factory = CreateFactory();
        using var ws = await ConnectAsync(factory, "/ws", LocalUiAuth.Token);
        var entry = Entry("mine");

        await MessageSerializer.SendAsync(ws, Add(entry), CancellationToken.None);
        await ReceiveUntilAsync(ws, m => m.Type == MessageTypes.LauncherSync && m.LauncherEntries?.Count == 1);
        await MessageSerializer.SendAsync(ws, Launch(), CancellationToken.None);
        var launchReply = await ReceiveUntilAsync(ws, m => m.CorrelationId == "launch");

        Assert.True(launchReply.CommandSuccess);
        Assert.Equal(entry.Id, Assert.Single(_storage.Entries).Id);
        Assert.Equal(Path.GetFullPath(_target), Assert.Single(_starts).FileName);
    }

    [Theory]
    [InlineData("/ws/desktop", null)]
    [InlineData("/ws/desktop", "not-the-token")]
    [InlineData("/ws/files", null)]
    [InlineData("/ws/files", "not-the-token")]
    public async Task StreamChannel_UnpairedLoopbackWithoutTheToken_IsRefused(string path, string? token)
    {
        using var factory = CreateFactory();

        var noId = await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync(factory, path, token));
        var unknownId = await Assert.ThrowsAnyAsync<Exception>(
            () => ConnectAsync(factory, path + "?clientId=nobody", token));

        Assert.Contains("401", noId.Message);
        Assert.Contains("403", unknownId.Message);
    }

    [Theory]
    [InlineData("/ws/desktop")]
    [InlineData("/ws/files")]
    public async Task StreamChannel_TheLocalUi_IsAdmittedWithoutAChallenge(string path)
    {
        using var factory = CreateFactory();
        using var ws = await ConnectAsync(factory, path, LocalUiAuth.Token);

        Assert.True(await StaysQuietAsync(ws), "The local UI must not be challenged or closed.");
    }

    [Theory]
    [InlineData("/ws/desktop", null)]
    [InlineData("/ws/desktop", "not-the-token")]
    [InlineData("/ws/files", null)]
    [InlineData("/ws/files", "not-the-token")]
    public async Task StreamChannel_PairedLoopbackWithoutTheToken_MustProveItsSecret(string path, string? token)
    {
        using var factory = CreateFactory();
        var clientId = $"paired-{Guid.NewGuid():N}";
        var secret = RandomNumberGenerator.GetBytes(32);
        factory.Services.GetRequiredService<PairedClientRegistry>().RegisterClient(clientId, secret);

        using var bad = await ConnectAsync(factory, $"{path}?clientId={clientId}", token);
        await AnswerChallengeAsync(bad, clientId, RandomNumberGenerator.GetBytes(32));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var refusal = await bad.ReceiveAsync(new byte[1024], budget.Token);
        Assert.Equal(WebSocketMessageType.Close, refusal.MessageType);

        using var good = await ConnectAsync(factory, $"{path}?clientId={clientId}", token);
        await AnswerChallengeAsync(good, clientId, secret);
        Assert.True(await StaysQuietAsync(good), "A proven paired client must not be closed.");
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("192.168.1.50", false)]
    [InlineData("100.64.0.5", false)]
    public void TheToken_OnlyCountsFromLoopback(string address, bool expected) =>
        Assert.Equal(expected, LocalUiRequest.At(IPAddress.Parse(address)));

    private static async Task AnswerChallengeAsync(WebSocket ws, string clientId, byte[] secret)
    {
        var challenge = await ReceiveUntilAsync(ws, _ => true);
        Assert.Equal(MessageTypes.ReconnectChallenge, challenge.Type);
        var nonce = Convert.FromBase64String(challenge.ReconnectChallenge!.NonceBase64);
        await MessageSerializer.SendAsync(ws, new RemexMessage
        {
            Type = MessageTypes.ReconnectProof,
            ReconnectProof = new ReconnectProof
            {
                ClientId = clientId,
                ProofHmacBase64 = Convert.ToBase64String(HMACSHA256.HashData(secret, nonce)),
            },
        }, CancellationToken.None);
    }

    /// <summary>True when the host sends nothing, not even a close. Cancelling aborts the socket, so call it last.</summary>
    private static async Task<bool> StaysQuietAsync(WebSocket ws)
    {
        using var window = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            await ws.ReceiveAsync(new byte[64 * 1024], window.Token);
            return false;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
    }

    private sealed class LoopbackAddressStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => builder =>
        {
            builder.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Loopback;
                context.Connection.LocalIpAddress = IPAddress.Loopback;
                return nextMiddleware();
            });
            next(builder);
        };
    }

    private sealed class MemoryStorage : ILauncherStorageService
    {
        public List<AppEntry> Entries { get; } = [];

        public Task<List<AppEntry>> LoadEntriesAsync() => Task.FromResult(Entries.ToList());

        public Task SaveEntriesAsync(IEnumerable<AppEntry> entries)
        {
            var copy = entries.ToList();
            Entries.Clear();
            Entries.AddRange(copy);
            return Task.CompletedTask;
        }
    }

    private sealed class DecliningLauncher : IUnelevatedLauncher
    {
        public UnelevatedLaunchResult TryLaunch(string target, string? arguments, string? workingDirectory) =>
            UnelevatedLaunchResult.NotNeeded;
    }
}
