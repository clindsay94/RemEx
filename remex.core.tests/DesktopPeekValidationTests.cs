using Remex.Core.Messages;
using Remex.Core.Models;
using Remex.Core.Serialization;
using Remex.Core.Validation;

namespace Remex.Core.Tests;

/// <summary>The live-peek limits and wire shape (RemEx-xxz5f).</summary>
public class DesktopPeekValidationTests
{
    [Theory]
    [InlineData(160, true)]
    [InlineData(320, true)]
    [InlineData(480, true)]
    [InlineData(159, false)]
    [InlineData(481, false)]
    [InlineData(0, false)]
    [InlineData(-480, false)]
    public void TheWidthMustBeInRange(int maxWidth, bool valid) =>
        Assert.Equal(valid, DesktopPeekValidation.IsValidRequest(new DesktopPeekRequest { MaxWidth = maxWidth }));

    [Fact]
    public void ANullRequestIsInvalid() => Assert.False(DesktopPeekValidation.IsValidRequest(null));

    [Theory]
    [InlineData("ok", true)]
    [InlineData("locked", true)]
    [InlineData("held", true)]
    [InlineData("busy", true)]
    [InlineData("unavailable", true)]
    [InlineData("OK", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyTheFiveStatesAreValid(string? state, bool valid) =>
        Assert.Equal(valid, DesktopPeekValidation.IsValidState(state));

    [Fact]
    public void EveryListedStateIsValid()
    {
        Assert.Equal(5, DesktopPeekValidation.States.Count);
        Assert.All(DesktopPeekValidation.States, s => Assert.True(DesktopPeekValidation.IsValidState(s)));
    }

    [Fact]
    public void TheLimitsMatchTheSpec()
    {
        Assert.Equal(1000, DesktopPeekValidation.MinRequestIntervalMs);
        Assert.Equal(480, DesktopPeekValidation.MaxWidth);
        Assert.True(DesktopPeekValidation.MaxJpegBytes > 0);
    }

    [Fact]
    public void TheEnvelopeCarriesBothPayloadsUnderCamelCaseNames()
    {
        var request = RemexJson.Serialize(
            new RemexMessage { Type = MessageTypes.DesktopPeekRequest, DesktopPeekRequest = new DesktopPeekRequest { MaxWidth = 480 } },
            RemexJsonSerializerContext.Default.RemexMessage);
        Assert.Contains("\"type\":\"desktop_peek_request\"", request, StringComparison.Ordinal);
        Assert.Contains("\"desktopPeekRequest\":{\"maxWidth\":480}", request, StringComparison.Ordinal);

        var json = RemexJson.Serialize(
            new RemexMessage
            {
                Type = MessageTypes.DesktopPeekResponse,
                CorrelationId = "c-1",
                DesktopPeekResponse = new DesktopPeekResponse { State = "ok", JpegBase64 = "AAEC", Width = 480, Height = 270 },
            },
            RemexJsonSerializerContext.Default.RemexMessage);
        var back = RemexJson.Deserialize(json, RemexJsonSerializerContext.Default.RemexMessage);

        Assert.NotNull(back);
        Assert.Equal("desktop_peek_response", back.Type);
        Assert.Equal("c-1", back.CorrelationId);
        Assert.Equal(new DesktopPeekResponse { State = "ok", JpegBase64 = "AAEC", Width = 480, Height = 270 }, back.DesktopPeekResponse);
    }

    [Fact]
    public void ANonOkReplyLeavesTheImageOutOfTheJson()
    {
        var json = RemexJson.Serialize(
            new DesktopPeekResponse { State = "locked" },
            RemexJsonSerializerContext.Default.DesktopPeekResponse);

        Assert.Equal("{\"state\":\"locked\",\"width\":0,\"height\":0}", json);
    }
}
