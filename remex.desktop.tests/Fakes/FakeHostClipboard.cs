using Remex.Core.Services.Clipboard;

namespace Remex.Desktop.Tests.Fakes;

/// <summary>A PC clipboard a test fills by hand; writes are refused because the phone window only reads.</summary>
internal sealed class FakeHostClipboard : IHostClipboard
{
    /// <summary>What a read returns. Null means the clipboard could not be read at all.</summary>
    public string? Contents { get; set; }

    public int ReadCount { get; private set; }

    public Task<bool> SetTextAsync(string text, CancellationToken ct = default) => Task.FromResult(false);

    public Task<string?> GetTextAsync(CancellationToken ct = default)
    {
        ReadCount++;
        return Task.FromResult(Contents);
    }
}
