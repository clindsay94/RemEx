using System.Text.Json;
using Remex.Core.Messages;
using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Models;
using Remex.Core.Serialization;

namespace Remex.Core.Tests;

/// <summary>
/// The phone-screen messages survive the wire under the spec's names, and a malformed one costs its own
/// slot rather than the session (RemEx-lycq5, spec §3.3).
/// </summary>
/// <remarks>
/// The Kotlin side builds and parses these by hand, so the field names are pinned against the spec's
/// list rather than only round-tripped: a round trip through this serializer alone would pass on a name
/// only the PC agrees with.
/// </remarks>
public class PhoneScreenWireTests
{
    private static string Serialize(RemexMessage m) =>
        RemexJson.Serialize(m, RemexJsonSerializerContext.Relaxed.RemexMessage);

    private static RemexMessage? Deserialize(string json) =>
        RemexJson.Deserialize(json, RemexJsonSerializerContext.Default.RemexMessage);

    private static readonly PhoneScreenRequestPayload Request = new()
    {
        RequestId = "req-1",
        InReplyTo = "offer-1",
        StreamToken = "abcdefghijklmnopqrstuvwxyz-_ABCDEFGHIJ01234",
        PcName = "Connor's PC",
        WantsControl = false,
        MaxFps = 30,
        MaxLongEdge = 1600,
        BitrateKbps = 6000,
    };

    private static readonly PhoneScreenResponsePayload Response = new()
    {
        RequestId = "req-1",
        Accepted = false,
        Reason = "declined",
        Capabilities = new PhoneScreenCapabilities { Control = false, Typing = true, Apps = false, Copy = true },
    };

    private static readonly PhoneScreenMetaPayload Meta = new()
    {
        SessionId = "req-1",
        StreamSerial = 2,
        Width = 1080,
        Height = 2400,
        Rotation = 90,
        Fps = 30,
        BitrateKbps = 6000,
        EncoderName = "c2.qti.avc.encoder",
        CapturedScope = PhoneScreenCapturedScopes.App,
        Capabilities = new PhoneScreenCapabilities { Control = true, Typing = true },
    };

    // Every field at once is never a valid input; it is here only so every name is pinned on the wire.
    private static readonly PhoneScreenInputPayload Input = new()
    {
        SessionId = "req-1",
        Seq = 7,
        StreamSerial = 2,
        Kind = PhoneScreenInputKinds.Swipe,
        X = 0.1f,
        Y = 0.9f,
        X2 = 0.2f,
        Y2 = 0.3f,
        DurationMs = 300,
        Dy = -2f,
        Scale = 1.25f,
        KeyName = PhoneScreenKeyNames.Enter,
        Meta = 3,
        Text = "hi",
        Phase = PhoneScreenTouchPhases.Move,
    };

    /// <summary>Every phone-screen message, fully populated so no optional field is omitted.</summary>
    private static IEnumerable<(RemexMessage Message, string Slot, string[] Fields)> AllMessages()
    {
        yield return (new RemexMessage { Type = MessageTypes.PhoneScreenRequest, PhoneScreenRequest = Request },
            "phoneScreenRequest",
            ["requestId", "inReplyTo", "streamToken", "pcName", "wantsControl", "maxFps", "maxLongEdge", "bitrateKbps"]);
        yield return (new RemexMessage { Type = MessageTypes.PhoneScreenStop, PhoneScreenStop = new PhoneScreenStopPayload { SessionId = "req-1" } },
            "phoneScreenStop", ["sessionId"]);
        yield return (new RemexMessage { Type = MessageTypes.PhoneScreenOffer, PhoneScreenOffer = new PhoneScreenOfferPayload { OfferId = "offer-1" } },
            "phoneScreenOffer", ["offerId"]);
        yield return (new RemexMessage { Type = MessageTypes.PhoneScreenResponse, PhoneScreenResponse = Response },
            "phoneScreenResponse", ["requestId", "accepted", "reason", "capabilities"]);
        yield return (new RemexMessage
            {
                Type = MessageTypes.PhoneScreenState,
                PhoneScreenState = new PhoneScreenStatePayload { SessionId = "req-1", State = PhoneScreenStates.Stopped, Reason = "user" },
            },
            "phoneScreenState", ["sessionId", "state", "reason"]);
        yield return (new RemexMessage { Type = MessageTypes.PhoneScreenMeta, PhoneScreenMeta = Meta },
            "phoneScreenMeta",
            ["sessionId", "streamSerial", "width", "height", "rotation", "fps", "bitrateKbps", "encoderName", "capturedScope", "capabilities"]);
        yield return (new RemexMessage { Type = MessageTypes.PhoneScreenKeyframe, PhoneScreenKeyframe = new PhoneScreenKeyframePayload { SessionId = "req-1" } },
            "phoneScreenKeyframe", ["sessionId"]);
        yield return (new RemexMessage
            {
                Type = MessageTypes.PhoneScreenTune,
                PhoneScreenTune = new PhoneScreenTunePayload { SessionId = "req-1", Fps = 5, BitrateKbps = 800 },
            },
            "phoneScreenTune", ["sessionId", "fps", "bitrateKbps"]);
        yield return (new RemexMessage { Type = MessageTypes.PhoneScreenInput, PhoneScreenInput = Input },
            "phoneScreenInput",
            ["sessionId", "seq", "streamSerial", "kind", "x", "y", "x2", "y2", "durationMs", "dy", "scale", "keyName", "meta", "text", "phase"]);
    }

    private static object? SlotValue(RemexMessage m) => m.Type switch
    {
        MessageTypes.PhoneScreenRequest => m.PhoneScreenRequest,
        MessageTypes.PhoneScreenStop => m.PhoneScreenStop,
        MessageTypes.PhoneScreenOffer => m.PhoneScreenOffer,
        MessageTypes.PhoneScreenResponse => m.PhoneScreenResponse,
        MessageTypes.PhoneScreenState => m.PhoneScreenState,
        MessageTypes.PhoneScreenMeta => m.PhoneScreenMeta,
        MessageTypes.PhoneScreenKeyframe => m.PhoneScreenKeyframe,
        MessageTypes.PhoneScreenTune => m.PhoneScreenTune,
        MessageTypes.PhoneScreenInput => m.PhoneScreenInput,
        _ => throw new InvalidOperationException(m.Type),
    };

    [Fact]
    public void EveryPayloadRoundTripsThroughTheSourceGeneratedContext()
    {
        var messages = AllMessages().ToList();
        Assert.Equal(9, messages.Count);

        foreach (var (sent, _, _) in messages)
        {
            var arrived = Deserialize(Serialize(sent));

            Assert.NotNull(arrived);
            Assert.Equal(sent.Type, arrived!.Type);
            Assert.NotNull(SlotValue(arrived));
            Assert.Equal(SlotValue(sent), SlotValue(arrived));
        }
    }

    [Fact]
    public void FieldNamesMatchTheSpec()
    {
        foreach (var (message, slot, fields) in AllMessages())
        {
            using var document = JsonDocument.Parse(Serialize(message));
            Assert.True(document.RootElement.TryGetProperty(slot, out var payload), $"{message.Type} is not carried in {slot}");

            var written = payload.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal);
            Assert.Equal(fields.OrderBy(n => n, StringComparer.Ordinal), written);
        }

        using var response = JsonDocument.Parse(Serialize(AllMessages().Single(m => m.Slot == "phoneScreenResponse").Message));
        var capabilities = response.RootElement.GetProperty("phoneScreenResponse").GetProperty("capabilities")
            .EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal);
        Assert.Equal(new[] { "apps", "control", "copy", "typing" }, capabilities);
    }

    [Fact]
    public void TheShapesTheKotlinSideBuildsDeserialize()
    {
        var offer = Deserialize("""{"type":"phone_screen_offer","protocolVersion":2,"phoneScreenOffer":{"offerId":"o-1"}}""");
        var response = Deserialize(
            """{"type":"phone_screen_response","protocolVersion":2,"phoneScreenResponse":{"requestId":"r-1","accepted":true,"capabilities":{"control":false,"typing":false,"apps":false,"copy":false}}}""");
        var meta = Deserialize(
            """{"type":"phone_screen_meta","protocolVersion":2,"phoneScreenMeta":{"sessionId":"r-1","streamSerial":1,"width":720,"height":1600,"rotation":0,"fps":30,"bitrateKbps":4000,"encoderName":"OMX.x","capturedScope":"screen"}}""");

        Assert.Equal("o-1", offer!.PhoneScreenOffer!.OfferId);
        Assert.True(response!.PhoneScreenResponse!.Accepted);
        Assert.Null(response.PhoneScreenResponse.Reason);
        Assert.Equal(720, meta!.PhoneScreenMeta!.Width);
        Assert.Equal(PhoneScreenCapturedScopes.Screen, meta.PhoneScreenMeta.CapturedScope);
    }

    [Theory]
    [InlineData("""{"type":"phone_screen_request","phoneScreenRequest":{"requestId":"r","maxFps":"thirty"}}""")]
    [InlineData("""{"type":"phone_screen_stop","phoneScreenStop":"r-1"}""")]
    [InlineData("""{"type":"phone_screen_offer","phoneScreenOffer":{"offerId":7}}""")]
    [InlineData("""{"type":"phone_screen_response","phoneScreenResponse":{"requestId":"r","accepted":"yes"}}""")]
    [InlineData("""{"type":"phone_screen_response","phoneScreenResponse":{"requestId":"r","accepted":false,"capabilities":[]}}""")]
    [InlineData("""{"type":"phone_screen_state","phoneScreenState":{"sessionId":["r"],"state":"stopped"}}""")]
    [InlineData("""{"type":"phone_screen_meta","phoneScreenMeta":{"sessionId":"r","width":"wide"}}""")]
    [InlineData("""{"type":"phone_screen_keyframe","phoneScreenKeyframe":[]}""")]
    [InlineData("""{"type":"phone_screen_tune","phoneScreenTune":{"sessionId":"r","fps":1.5}}""")]
    [InlineData("""{"type":"phone_screen_input","phoneScreenInput":{"sessionId":"r","seq":"one","kind":"tap"}}""")]
    [InlineData("""{"type":"phone_screen_input","phoneScreenInput":{"sessionId":"r","seq":1,"kind":"tap","x":"left"}}""")]
    [InlineData("""{"type":"phone_screen_input","phoneScreenInput":"tap"}""")]
    public void AMalformedSlotNullsTheSlotNotTheEnvelope(string json)
    {
        // A null envelope is what PingPongHandler's receive loop treats as a disconnect, so a strict
        // reader would let one bad phone-screen message drop the phone's session for every feature.
        var arrived = Deserialize(json);

        Assert.NotNull(arrived);
        Assert.StartsWith("phone_screen_", arrived!.Type, StringComparison.Ordinal);
        Assert.Null(SlotValue(arrived));
    }

    [Fact]
    public void TheWireValuesAreTheConstants()
    {
        Assert.Equal("phone_screen_request", MessageTypes.PhoneScreenRequest);
        Assert.Equal("phone_screen_stop", MessageTypes.PhoneScreenStop);
        Assert.Equal("phone_screen_offer", MessageTypes.PhoneScreenOffer);
        Assert.Equal("phone_screen_response", MessageTypes.PhoneScreenResponse);
        Assert.Equal("phone_screen_state", MessageTypes.PhoneScreenState);
        Assert.Equal("phone_screen_meta", MessageTypes.PhoneScreenMeta);
        Assert.Equal("phone_screen_keyframe", MessageTypes.PhoneScreenKeyframe);
        Assert.Equal("phone_screen_tune", MessageTypes.PhoneScreenTune);
        Assert.Equal("phone_screen_input", MessageTypes.PhoneScreenInput);
    }

    [Fact]
    public void AMetaWithoutCapabilitiesStillDeserializes()
    {
        // A phase 1 phone never sends capabilities on meta; absent means "unchanged", so it must stay null.
        var old = Deserialize(
            """{"type":"phone_screen_meta","protocolVersion":2,"phoneScreenMeta":{"sessionId":"r-1","streamSerial":1,"width":720,"height":1600,"rotation":0,"fps":30,"bitrateKbps":4000,"capturedScope":"screen"}}""");
        var current = Deserialize(
            """{"type":"phone_screen_meta","protocolVersion":2,"phoneScreenMeta":{"sessionId":"r-1","streamSerial":2,"width":720,"height":1600,"rotation":0,"fps":30,"bitrateKbps":4000,"capturedScope":"screen","capabilities":{"control":true,"typing":false}}}""");

        Assert.Equal(720, old!.PhoneScreenMeta!.Width);
        Assert.Null(old.PhoneScreenMeta.Capabilities);
        Assert.True(current!.PhoneScreenMeta!.Capabilities!.Control);
        Assert.False(current.PhoneScreenMeta.Capabilities.Typing);
    }

    [Fact]
    public void ATouchCarriesItsPhaseAndNothingElse()
    {
        Assert.Equal("touch", PhoneScreenInputKinds.Touch);
        Assert.Equal(
            new[] { "down", "move", "up", "cancel" },
            new[] { PhoneScreenTouchPhases.Down, PhoneScreenTouchPhases.Move, PhoneScreenTouchPhases.Up, PhoneScreenTouchPhases.Cancel });

        var touch = new RemexMessage
        {
            Type = MessageTypes.PhoneScreenInput,
            PhoneScreenInput = new PhoneScreenInputPayload
            {
                SessionId = "req-1", Seq = 3, StreamSerial = 2, Kind = PhoneScreenInputKinds.Touch, X = 0.25f, Y = 0.75f,
                Phase = PhoneScreenTouchPhases.Down,
            },
        };

        using var document = JsonDocument.Parse(Serialize(touch));
        var input = document.RootElement.GetProperty("phoneScreenInput");
        Assert.Equal(
            new[] { "kind", "phase", "seq", "sessionId", "streamSerial", "x", "y" },
            input.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal("down", input.GetProperty("phase").GetString());

        var arrived = Deserialize(
            """{"type":"phone_screen_input","protocolVersion":2,"phoneScreenInput":{"sessionId":"r-1","seq":4,"streamSerial":2,"kind":"touch","phase":"cancel","x":0.5,"y":0.5}}""");
        Assert.Equal(PhoneScreenTouchPhases.Cancel, arrived!.PhoneScreenInput!.Phase);
    }

    [Fact]
    public void UnusedInputFieldsStayOffTheWire()
    {
        var tap = new RemexMessage
        {
            Type = MessageTypes.PhoneScreenInput,
            PhoneScreenInput = new PhoneScreenInputPayload
            {
                SessionId = "req-1", Seq = 1, StreamSerial = 2, Kind = PhoneScreenInputKinds.Tap, X = 0.25f, Y = 0.75f,
            },
        };
        var key = tap with
        {
            PhoneScreenInput = new PhoneScreenInputPayload
            {
                SessionId = "req-1", Seq = 2, StreamSerial = 2, Kind = PhoneScreenInputKinds.Key, KeyName = PhoneScreenKeyNames.Enter, Meta = 0,
            },
        };

        foreach (var json in new[]
                 {
                     Serialize(tap),
                     RemexJson.Serialize(tap, RemexJsonSerializerContext.Default.RemexMessage),
                 })
        {
            using var document = JsonDocument.Parse(json);
            var written = document.RootElement.GetProperty("phoneScreenInput").EnumerateObject().Select(p => p.Name)
                .OrderBy(n => n, StringComparer.Ordinal);
            Assert.Equal(new[] { "kind", "seq", "sessionId", "streamSerial", "x", "y" }, written);
        }

        // A zero meta is a used field, not an absent one, so it is still written.
        using var keyDocument = JsonDocument.Parse(Serialize(key));
        var keyFields = keyDocument.RootElement.GetProperty("phoneScreenInput").EnumerateObject().Select(p => p.Name)
            .OrderBy(n => n, StringComparer.Ordinal);
        Assert.Equal(new[] { "keyName", "kind", "meta", "seq", "sessionId", "streamSerial" }, keyFields);
    }

    [Fact]
    public void ThePhoneAdvertisesPhoneScreenAndAnOlderPhoneDefaultsToFalse()
    {
        var json = RemexJson.Serialize(
            new ClientCapabilities { SupportsPhoneScreen = true }, RemexJsonSerializerContext.Default.ClientCapabilities);

        Assert.Contains("\"supportsPhoneScreen\":true", json, StringComparison.Ordinal);
        Assert.False(RemexJson.Deserialize("{}", RemexJsonSerializerContext.Default.ClientCapabilities)!.SupportsPhoneScreen);
    }
}
