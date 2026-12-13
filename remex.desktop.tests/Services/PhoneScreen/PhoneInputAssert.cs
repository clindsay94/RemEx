using FluentAssertions;
using Remex.Core.Messages.PhoneScreen;
using Remex.Core.Services.PhoneScreen;
using Remex.Core.Validation;

namespace Remex.Desktop.Tests.Services.PhoneScreen;

/// <summary>Every input a mapper produces must pass the wire validator as it stands.</summary>
internal static class PhoneInputAssert
{
    public static PhoneScreenInput Valid(PhoneScreenInput? input)
    {
        input.Should().NotBeNull();
        var payload = new PhoneScreenInputPayload
        {
            SessionId = "req-1",
            Seq = 1,
            StreamSerial = 1,
            Kind = input!.Kind,
            X = input.X,
            Y = input.Y,
            X2 = input.X2,
            Y2 = input.Y2,
            DurationMs = input.DurationMs,
            Dy = input.Dy,
            Scale = input.Scale,
            KeyName = input.KeyName,
            Meta = input.Kind == PhoneScreenInputKinds.Key ? input.Meta : null,
            Text = input.Text,
            Phase = input.Phase,
        };

        PhoneScreenInputValidation.TryNormalize(payload, out _, out var error).Should().BeTrue(error);
        return input;
    }
}
