using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Remex.Agent.Handlers;
using Remex.Core.Messages;
using Remex.Core.Models;
using Remex.Core.Services.Security;
using Remex.Agent.Services.Security;

namespace Remex.Agent.Tests;

public sealed class PairingServiceTests
{
    private readonly Mock<ICertificateService> _certSvc = new();
    private readonly string _fakeSpkiBase64;

    public PairingServiceTests()
    {
        _fakeSpkiBase64 = Convert.ToBase64String(new byte[32]);
        _certSvc.Setup(c => c.GetSpkiSha256Base64()).Returns(_fakeSpkiBase64);
    }

    private PairingService CreateService() =>
        new(NullLogger<PairingService>.Instance, _certSvc.Object);

    // ── StartPairingAsync ──────────────────────────────────────────────────────

    [Fact]
    public async Task StartPairing_ReturnsValidState_WithNonEmptyPin()
    {
        var svc = CreateService();

        var state = await svc.StartPairingAsync(CancellationToken.None);

        Assert.NotNull(state.HostPublicKeyBase64);
        Assert.Equal(6, state.Pin.Length);
        Assert.True(state.Pin.All(char.IsDigit));
        Assert.True(state.ExpiresAtUnixMs > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    [Fact]
    public async Task TryGetActivePinInfo_ReturnsCurrentSessionSnapshot()
    {
        var svc = CreateService();

        var state = await svc.StartPairingAsync(CancellationToken.None);

        Assert.True(svc.TryGetActivePinInfo(out var pin, out var expiresAtUnixMs));
        Assert.Equal(state.Pin, pin);
        Assert.Equal(state.ExpiresAtUnixMs, expiresAtUnixMs);
    }

    [Fact]
    public async Task GetOrStartPairing_ReturnsExistingSessionSnapshot_WhenSessionAlreadyActive()
    {
        var svc = CreateService();

        var started = await svc.StartPairingAsync(CancellationToken.None);
        var reused = await svc.GetOrStartPairingAsync(CancellationToken.None);

        Assert.Equal(started, reused);
    }

    [Fact]
    public async Task TryGetActivePinInfo_ReturnsFalse_AfterSessionCancelled()
    {
        var svc = CreateService();

        await svc.StartPairingAsync(CancellationToken.None);
        svc.CancelPairing();

        Assert.False(svc.TryGetActivePinInfo(out var pin, out var expiresAtUnixMs));
        Assert.Equal(string.Empty, pin);
        Assert.Equal(0, expiresAtUnixMs);
    }

    [Fact]
    public async Task TryGetActivePinInfo_ReturnsFalse_WhenSemaphoreIsContended()
    {
        var svc = CreateService();
        await svc.StartPairingAsync(CancellationToken.None);

        var lockField = typeof(PairingService).GetField("_lock", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var semaphore = (SemaphoreSlim)lockField.GetValue(svc)!;
        await semaphore.WaitAsync();
        try
        {
            var queryTask = Task.Run(() =>
            {
                var success = svc.TryGetActivePinInfo(out var pin, out var expiresAtUnixMs);
                return (success, pin, expiresAtUnixMs);
            });

            var completed = await Task.WhenAny(queryTask, Task.Delay(TimeSpan.FromMilliseconds(250)));
            Assert.Same(queryTask, completed);

            var result = await queryTask;
            Assert.False(result.success);
            Assert.Equal(string.Empty, result.pin);
            Assert.Equal(0, result.expiresAtUnixMs);
        }
        finally
        {
            semaphore.Release();
        }
    }

    [Fact]
    public async Task StartPairing_SetsIsPairingActive()
    {
        var svc = CreateService();

        await svc.StartPairingAsync(CancellationToken.None);

        Assert.True(svc.IsPairingActive);
    }

    [Fact]
    public async Task StartPairing_WhenSessionAlreadyActive_ThrowsInvalidOperation()
    {
        var svc = CreateService();
        await svc.StartPairingAsync(CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => svc.StartPairingAsync(CancellationToken.None));
    }

    // ── Expiry ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task IsPairingActive_ReturnsFalse_WhenSessionExpired()
    {
        var svc = CreateService();
        await svc.StartPairingAsync(CancellationToken.None);

        var field = typeof(PairingService).GetField(
            "_expiresAtUnixMs", BindingFlags.NonPublic | BindingFlags.Instance)!;
        field.SetValue(svc, DateTimeOffset.UtcNow.AddSeconds(-1).ToUnixTimeMilliseconds());

        Assert.False(svc.IsPairingActive);
    }

    [Fact]
    public async Task VerifyClientHmac_ReturnsFalse_WhenSessionExpired()
    {
        var svc = CreateService();
        await svc.StartPairingAsync(CancellationToken.None);

        var field = typeof(PairingService).GetField(
            "_expiresAtUnixMs", BindingFlags.NonPublic | BindingFlags.Instance)!;
        field.SetValue(svc, DateTimeOffset.UtcNow.AddSeconds(-1).ToUnixTimeMilliseconds());

        var result = await svc.VerifyClientHmacAsync("anyhmac", CancellationToken.None);

        Assert.False(result);
    }

    // ── ECDH round-trip ───────────────────────────────────────────────────────

    [Fact]
    public async Task DeriveSessionKey_AndVerifyClientHmac_FullRoundTrip()
    {
        var svc = CreateService();
        var state = await svc.StartPairingAsync(CancellationToken.None);

        using var clientEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var clientPubBase64 = Convert.ToBase64String(
            clientEcdh.PublicKey.ExportSubjectPublicKeyInfo());

        await svc.DeriveSessionKeyAsync(clientPubBase64, CancellationToken.None);

        // Derive the same session key client-side
        using var hostPeer = ECDiffieHellman.Create();
        hostPeer.ImportSubjectPublicKeyInfo(
            Convert.FromBase64String(state.HostPublicKeyBase64), out _);
        var clientSharedSecret = clientEcdh.DeriveRawSecretAgreement(hostPeer.PublicKey);
        var certSpkiHash = Convert.FromBase64String(_fakeSpkiBase64);
        var clientSessionKey = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            clientSharedSecret,
            outputLength: 32,
            salt: certSpkiHash,
            info: Encoding.UTF8.GetBytes("remex-pair-v1"));

        // Client computes ack HMAC: HMAC(sessionKey, "ack:" + PIN)
        var clientHmac = Convert.ToBase64String(
            HMACSHA256.HashData(clientSessionKey, Encoding.UTF8.GetBytes("ack:" + state.Pin)));

        var result = await svc.VerifyClientHmacAndCaptureSecretAsync(clientHmac, CancellationToken.None);

        Assert.True(result.Verified);
        Assert.Equal(clientSessionKey, result.ReconnectSecret);
        // The host's proof comes from verification, under its own label, and only on success.
        var expectedHostProof = Convert.ToBase64String(HMACSHA256.HashData(
            clientSessionKey, Encoding.UTF8.GetBytes(PairingProtocol.HostProofLabel + state.Pin)));
        Assert.Equal(expectedHostProof, result.HostProofBase64);
        Assert.False(svc.IsPairingActive);
    }

    [Fact]
    public async Task VerifyClientHmacAndCapture_WithWrongProof_ReturnsNoHostProof()
    {
        var svc = CreateService();
        await svc.StartPairingAsync(CancellationToken.None);

        using var clientEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        await svc.DeriveSessionKeyAsync(
            Convert.ToBase64String(clientEcdh.PublicKey.ExportSubjectPublicKeyInfo()), CancellationToken.None);

        var result = await svc.VerifyClientHmacAndCaptureSecretAsync(
            Convert.ToBase64String(new byte[32]), CancellationToken.None);

        Assert.False(result.Verified);
        Assert.Null(result.HostProofBase64);
        Assert.Empty(result.ReconnectSecret);
    }

    [Fact]
    public async Task VerifyClientHmac_WithWrongHmac_ReturnsFalse()
    {
        var svc = CreateService();
        await svc.StartPairingAsync(CancellationToken.None);

        using var clientEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var clientPubBase64 = Convert.ToBase64String(
            clientEcdh.PublicKey.ExportSubjectPublicKeyInfo());
        await svc.DeriveSessionKeyAsync(clientPubBase64, CancellationToken.None);

        var result = await svc.VerifyClientHmacAsync(
            Convert.ToBase64String(new byte[32]), CancellationToken.None);

        Assert.False(result);
    }

    [Fact]
    public async Task VerifyClientHmac_BeforeSessionKeyDerived_ReturnsFalse()
    {
        var svc = CreateService();
        await svc.StartPairingAsync(CancellationToken.None);

        var result = await svc.VerifyClientHmacAsync("anyhmac", CancellationToken.None);

        Assert.False(result);
    }

    [Fact]
    public async Task DeriveSessionKey_WithSameClientPublicKey_KeepsTheSameSessionKey()
    {
        var svc = CreateService();
        var state = await svc.StartPairingAsync(CancellationToken.None);

        using var clientEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var clientPubBase64 = Convert.ToBase64String(clientEcdh.PublicKey.ExportSubjectPublicKeyInfo());

        await svc.DeriveSessionKeyAsync(clientPubBase64, CancellationToken.None);
        await svc.DeriveSessionKeyAsync(clientPubBase64, CancellationToken.None);

        // A repeated request must not re-key: the proof made with the first key still verifies.
        using var hostPeer = ECDiffieHellman.Create();
        hostPeer.ImportSubjectPublicKeyInfo(Convert.FromBase64String(state.HostPublicKeyBase64), out _);
        var clientSessionKey = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            clientEcdh.DeriveRawSecretAgreement(hostPeer.PublicKey),
            outputLength: 32,
            salt: Convert.FromBase64String(_fakeSpkiBase64),
            info: Encoding.UTF8.GetBytes("remex-pair-v1"));
        var clientHmac = Convert.ToBase64String(
            HMACSHA256.HashData(clientSessionKey, Encoding.UTF8.GetBytes("ack:" + state.Pin)));

        Assert.True(await svc.VerifyClientHmacAsync(clientHmac, CancellationToken.None));
    }

    [Fact]
    public async Task DeriveSessionKey_WithDifferentClientPublicKey_Throws_AndPreservesOriginalBinding()
    {
        var svc = CreateService();
        var state = await svc.StartPairingAsync(CancellationToken.None);

        using var firstClient = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var firstClientPubBase64 = Convert.ToBase64String(firstClient.PublicKey.ExportSubjectPublicKeyInfo());
        await svc.DeriveSessionKeyAsync(firstClientPubBase64, CancellationToken.None);

        using var secondClient = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var secondClientPubBase64 = Convert.ToBase64String(secondClient.PublicKey.ExportSubjectPublicKeyInfo());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => svc.DeriveSessionKeyAsync(secondClientPubBase64, CancellationToken.None));

        using var hostPeer = ECDiffieHellman.Create();
        hostPeer.ImportSubjectPublicKeyInfo(Convert.FromBase64String(state.HostPublicKeyBase64), out _);
        var clientSharedSecret = firstClient.DeriveRawSecretAgreement(hostPeer.PublicKey);
        var certSpkiHash = Convert.FromBase64String(_fakeSpkiBase64);
        var clientSessionKey = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            clientSharedSecret,
            outputLength: 32,
            salt: certSpkiHash,
            info: Encoding.UTF8.GetBytes("remex-pair-v1"));
        var clientHmac = Convert.ToBase64String(
            HMACSHA256.HashData(clientSessionKey, Encoding.UTF8.GetBytes("ack:" + state.Pin)));

        var verified = await svc.VerifyClientHmacAsync(clientHmac, CancellationToken.None);

        Assert.True(verified);
    }

    // ── CancelPairing ─────────────────────────────────────────────────────────

    [Fact]
    public async Task CancelPairing_ClearsActiveSession()
    {
        var svc = CreateService();
        await svc.StartPairingAsync(CancellationToken.None);

        svc.CancelPairing();

        Assert.False(svc.IsPairingActive);
    }

    [Fact]
    public async Task CancelPairing_AllowsNewSessionToStart()
    {
        var svc = CreateService();
        await svc.StartPairingAsync(CancellationToken.None);
        svc.CancelPairing();

        var ex = await Record.ExceptionAsync(
            () => svc.StartPairingAsync(CancellationToken.None));

        Assert.Null(ex);
    }

    // ── Events ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task StartPairing_FiresPinDisplayedEvent()
    {
        var svc = CreateService();
        string? capturedPin = null;
        svc.PinDisplayed += (pin, _) => capturedPin = pin;

        var state = await svc.StartPairingAsync(CancellationToken.None);

        Assert.Equal(state.Pin, capturedPin);
    }

    [Fact]
    public async Task CancelPairing_FiresPinClearedEvent()
    {
        var svc = CreateService();
        await svc.StartPairingAsync(CancellationToken.None);
        var cleared = false;
        svc.PinCleared += () => cleared = true;

        svc.CancelPairing();

        Assert.True(cleared);
    }

    // ── Wrong-PIN throttle (RemEx-i9r99) ──────────────────────────────────────
    // Sessions are opened the way a phone opens them, through PairingHandler's pairing_request, so
    // the network path is the one under test. The PC paths are the service's own Start/GetOrStart.

    private static readonly DateTimeOffset ThrottleEpoch = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);

    private (PairingService Svc, PairingHandler Handler, FakeTimeProvider Time) CreateThrottleRig()
    {
        var time = new FakeTimeProvider(ThrottleEpoch);
        var svc = new PairingService(NullLogger<PairingService>.Instance, _certSvc.Object, time);
        var registry = new PairedClientRegistry(
            NullLogger<PairedClientRegistry>.Instance,
            Path.Combine(Path.GetTempPath(), $"remex-throttle-test-{Guid.NewGuid():N}.json"));
        var handler = new PairingHandler(NullLogger<PairingHandler>.Instance, svc, _certSvc.Object, registry);
        return (svc, handler, time);
    }

    // A phone's pairing_request with a fresh key. Returns the session key, or null when refused.
    private async Task<byte[]?> PhoneOpensAsync(PairingHandler handler)
    {
        using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var reply = await handler.HandlePairingRequestAsync(new RemexMessage
        {
            Type = MessageTypes.PairingRequest,
            PairingRequest = new PairingRequest
            {
                ClientPublicKeyBase64 = Convert.ToBase64String(ecdh.PublicKey.ExportSubjectPublicKeyInfo()),
                ClientName = "Throttle Test",
                ClientVersion = "4.0.0",
                PairingVersion = PairingProtocol.CurrentVersion,
            },
        }, CancellationToken.None);

        if (reply?.Type != MessageTypes.PairingResponse)
            return null;

        using var hostPeer = ECDiffieHellman.Create();
        hostPeer.ImportSubjectPublicKeyInfo(Convert.FromBase64String(reply.PairingResponse!.HostPublicKeyBase64), out _);
        return HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            ecdh.DeriveRawSecretAgreement(hostPeer.PublicKey),
            outputLength: 32,
            salt: Convert.FromBase64String(_fakeSpkiBase64),
            info: Encoding.UTF8.GetBytes("remex-pair-v1"));
    }

    private static Task<bool> GuessWrongAsync(PairingService svc) =>
        svc.VerifyClientHmacAsync(Convert.ToBase64String(new byte[32]), CancellationToken.None);

    private static Task<bool> ProveAsync(PairingService svc, byte[] sessionKey, string pin) =>
        svc.VerifyClientHmacAsync(
            Convert.ToBase64String(HMACSHA256.HashData(sessionKey, Encoding.UTF8.GetBytes("ack:" + pin))),
            CancellationToken.None);

    private static async Task BurnAsync(PairingService svc, int guesses = 5)
    {
        for (var i = 0; i < guesses; i++)
            Assert.False(await GuessWrongAsync(svc));
    }

    [Fact]
    public async Task Throttle_FifthWrongProof_BurnsTheSessionAndBlocksPhoneOpenedPairing()
    {
        var (svc, handler, _) = CreateThrottleRig();
        Assert.NotNull(await PhoneOpensAsync(handler));
        var pin = svc.GetActivePin();

        await BurnAsync(svc, 4);
        Assert.True(svc.IsPairingActive);
        Assert.Equal(pin, svc.GetActivePin());

        Assert.False(await GuessWrongAsync(svc));
        Assert.False(svc.IsPairingActive);

        // Blocked: the refusal opens nothing, so no PIN pops up on the PC.
        var shown = 0;
        svc.PinDisplayed += (_, _) => shown++;
        Assert.Null(await PhoneOpensAsync(handler));
        Assert.False(svc.IsPairingActive);
        Assert.Equal(0, shown);
    }

    [Fact]
    public async Task Throttle_FailuresSurviveADisconnect_SoTheFirstWrongProofOnTheNextSessionBurnsIt()
    {
        var (svc, handler, _) = CreateThrottleRig();
        Assert.NotNull(await PhoneOpensAsync(handler));
        await BurnAsync(svc, 4);

        // What a socket's disconnect cleanup does.
        svc.CancelPairing();

        Assert.NotNull(await PhoneOpensAsync(handler));
        Assert.False(await GuessWrongAsync(svc));
        Assert.False(svc.IsPairingActive);
        Assert.Null(await PhoneOpensAsync(handler));
    }

    [Fact]
    public async Task Throttle_BlockDoublesWithEachStrike_UpToFifteenMinutes()
    {
        var (svc, handler, time) = CreateThrottleRig();
        int[] expectedSeconds = [30, 60, 120, 240, 480, 900, 900];

        foreach (var seconds in expectedSeconds)
        {
            Assert.NotNull(await PhoneOpensAsync(handler));
            await BurnAsync(svc);

            time.Advance(TimeSpan.FromSeconds(seconds - 1));
            Assert.Null(await PhoneOpensAsync(handler));

            time.Advance(TimeSpan.FromSeconds(1));
            Assert.NotNull(await PhoneOpensAsync(handler));
            svc.CancelPairing();
        }
    }

    [Fact]
    public async Task Throttle_StartPairingOnThePc_WorksWhileBlocked_AndResetsTheThrottle()
    {
        var (svc, handler, _) = CreateThrottleRig();
        Assert.NotNull(await PhoneOpensAsync(handler));
        await BurnAsync(svc);
        Assert.Null(await PhoneOpensAsync(handler));

        await svc.StartPairingAsync(CancellationToken.None);
        Assert.True(svc.IsPairingActive);
        svc.CancelPairing();

        // Block lifted and count zeroed: four wrong proofs do not burn the next session.
        Assert.NotNull(await PhoneOpensAsync(handler));
        await BurnAsync(svc, 4);
        Assert.True(svc.IsPairingActive);
    }

    [Fact]
    public async Task Throttle_GetOrStartPairingOnThePc_WorksWhileBlocked_AndResetsTheThrottle()
    {
        var (svc, handler, _) = CreateThrottleRig();
        Assert.NotNull(await PhoneOpensAsync(handler));
        await BurnAsync(svc);
        Assert.Null(await PhoneOpensAsync(handler));

        await svc.GetOrStartPairingAsync(CancellationToken.None);
        Assert.True(svc.IsPairingActive);
        svc.CancelPairing();

        Assert.NotNull(await PhoneOpensAsync(handler));
        await BurnAsync(svc, 4);
        Assert.True(svc.IsPairingActive);
    }

    [Fact]
    public async Task Throttle_APcClickThatJoinsAPhoneOpenedSession_ForgivesNothing()
    {
        // K4: a peer opens a session and guesses four times; the PC user then clicks Show PIN.
        var (svc, handler, _) = CreateThrottleRig();
        Assert.NotNull(await PhoneOpensAsync(handler));
        var pin = svc.GetActivePin();
        await BurnAsync(svc, 4);

        var joined = await svc.GetOrStartPairingAsync(CancellationToken.None);
        Assert.Equal(pin, joined.Pin);

        Assert.False(await GuessWrongAsync(svc));
        Assert.False(svc.IsPairingActive);
        Assert.Null(await PhoneOpensAsync(handler));
    }

    [Fact]
    public async Task Throttle_ACorrectProof_ResetsTheCountAndTheStrikes()
    {
        var (svc, handler, time) = CreateThrottleRig();
        Assert.NotNull(await PhoneOpensAsync(handler));
        await BurnAsync(svc);
        time.Advance(TimeSpan.FromSeconds(30));

        var key = await PhoneOpensAsync(handler);
        Assert.NotNull(key);
        await BurnAsync(svc, 4);
        Assert.True(await ProveAsync(svc, key!, svc.GetActivePin()));

        // Count zeroed: four more wrong proofs leave the session alive.
        Assert.NotNull(await PhoneOpensAsync(handler));
        await BurnAsync(svc, 4);
        Assert.True(svc.IsPairingActive);

        // Strikes zeroed: the next burn blocks for 30 s again, not 60 s.
        Assert.False(await GuessWrongAsync(svc));
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.NotNull(await PhoneOpensAsync(handler));
    }

    [Fact]
    public async Task Throttle_AnHourOfContinuousGuessing_GetsAtMostFortyGuesses()
    {
        var (svc, handler, time) = CreateThrottleRig();
        var end = ThrottleEpoch.AddHours(1);
        var guesses = 0;

        while (time.GetUtcNow() < end)
        {
            if (!svc.IsPairingActive && await PhoneOpensAsync(handler) is null)
            {
                time.Advance(TimeSpan.FromSeconds(1));
                continue;
            }

            await GuessWrongAsync(svc);
            guesses++;
            Assert.True(guesses <= 40, $"{guesses} guesses inside the first hour.");
        }

        Assert.Equal(40, guesses);
    }

    [Fact]
    public async Task BlockSeconds_IsThirtyOnTheFifthWrongProof_AndZeroOnEveryOtherFailure()
    {
        var (svc, handler, _) = CreateThrottleRig();
        Assert.NotNull(await PhoneOpensAsync(handler));
        var wrong = Convert.ToBase64String(new byte[32]);

        for (var i = 0; i < 4; i++)
            Assert.Equal(0, (await svc.VerifyClientHmacAndCaptureSecretAsync(wrong, CancellationToken.None)).BlockSeconds);
        Assert.Equal(30, (await svc.VerifyClientHmacAndCaptureSecretAsync(wrong, CancellationToken.None)).BlockSeconds);

        // No session is left, so this proof is not counted and starts nothing.
        Assert.Equal(0, (await svc.VerifyClientHmacAndCaptureSecretAsync(wrong, CancellationToken.None)).BlockSeconds);
    }

    [Fact]
    public async Task BlockRemainingSeconds_RoundsUp_AndIsZeroAtTheInstant()
    {
        var (svc, handler, time) = CreateThrottleRig();
        Assert.Equal(0, svc.GetPhonePairingBlockRemainingSeconds());
        Assert.NotNull(await PhoneOpensAsync(handler));
        await BurnAsync(svc);

        Assert.Equal(30, svc.GetPhonePairingBlockRemainingSeconds());
        time.Advance(TimeSpan.FromSeconds(10.5));
        Assert.Equal(20, svc.GetPhonePairingBlockRemainingSeconds());
        time.Advance(TimeSpan.FromSeconds(18.7));
        Assert.Equal(1, svc.GetPhonePairingBlockRemainingSeconds());
        time.Advance(TimeSpan.FromSeconds(0.8));
        Assert.Equal(0, svc.GetPhonePairingBlockRemainingSeconds());
    }

    private static List<DateTimeOffset?> RecordBlockEvents(PairingService svc)
    {
        var events = new List<DateTimeOffset?>();
        svc.PhonePairingBlockChanged += events.Add;
        return events;
    }

    [Fact]
    public async Task Block_TheFifthWrongProof_ExposesTheDeadlineAndAnnouncesItOnce()
    {
        var (svc, handler, time) = CreateThrottleRig();
        var events = RecordBlockEvents(svc);
        Assert.NotNull(await PhoneOpensAsync(handler));
        await BurnAsync(svc);

        var expected = time.GetUtcNow().AddSeconds(30);
        Assert.Equal(expected, svc.PhonePairingBlockedUntil);
        Assert.Equal([expected], events);

        time.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(expected, svc.PhonePairingBlockedUntil);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(svc.PhonePairingBlockedUntil);
        Assert.Single(events);
    }

    [Fact]
    public async Task Block_TheSecondStrike_AnnouncesALaterDeadline()
    {
        var (svc, handler, time) = CreateThrottleRig();
        var events = RecordBlockEvents(svc);
        Assert.NotNull(await PhoneOpensAsync(handler));
        await BurnAsync(svc);
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.NotNull(await PhoneOpensAsync(handler));
        await BurnAsync(svc);

        var expected = time.GetUtcNow().AddSeconds(60);
        Assert.Equal(2, events.Count);
        Assert.Equal(expected, events[1]);
        Assert.Equal(expected, svc.PhonePairingBlockedUntil);
    }

    [Fact]
    public async Task Block_OpeningPairingOnThePc_AnnouncesItCleared()
    {
        var (svc, handler, _) = CreateThrottleRig();
        var events = RecordBlockEvents(svc);
        Assert.NotNull(await PhoneOpensAsync(handler));
        await BurnAsync(svc);

        await svc.GetOrStartPairingAsync(CancellationToken.None);

        Assert.Equal(2, events.Count);
        Assert.Null(events[1]);
        Assert.Null(svc.PhonePairingBlockedUntil);
    }

    [Fact]
    public async Task Block_ACorrectProofAfterTheBlockRanOut_AnnouncesItCleared()
    {
        var (svc, handler, time) = CreateThrottleRig();
        var events = RecordBlockEvents(svc);
        Assert.NotNull(await PhoneOpensAsync(handler));
        await BurnAsync(svc);
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.Single(events);

        var key = await PhoneOpensAsync(handler);
        Assert.NotNull(key);
        Assert.True(await ProveAsync(svc, key!, svc.GetActivePin()));

        Assert.Equal(2, events.Count);
        Assert.Null(events[1]);
    }

    [Fact]
    public async Task Block_NothingIsAnnounced_WhenNoBlockChanges()
    {
        var (svc, handler, _) = CreateThrottleRig();
        var events = RecordBlockEvents(svc);

        await svc.StartPairingAsync(CancellationToken.None);
        svc.CancelPairing();
        Assert.NotNull(await PhoneOpensAsync(handler));
        await BurnAsync(svc, 4);

        Assert.Empty(events);
        Assert.Null(svc.PhonePairingBlockedUntil);
    }
}
