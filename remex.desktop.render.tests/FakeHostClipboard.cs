using Remex.Core.Services.Clipboard;

namespace Remex.Desktop.Render.Tests;

/// <summary>A PC clipboard a test fills by hand; the phone window only reads it.</summary>
internal sealed class FakeHostClipboard : IHostClipboard
{
    /// <summary>What a read returns. Null means the clipboard could not be read at all.</summary>
    public string? Contents { get; set; }

    public Task<bool> SetTextAsync(string text, CancellationToken ct = default) => Task.FromResult(false);

    public Task<string?> GetTextAsync(CancellationToken ct = default) => Task.FromResult(Contents);
}
