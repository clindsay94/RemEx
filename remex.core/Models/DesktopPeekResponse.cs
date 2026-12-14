namespace Remex.Core.Models;

/// <summary>
/// The host's answer to a <see cref="DesktopPeekRequest"/>, sent as <c>desktop_peek_response</c>
/// (RemEx-xxz5f).
/// </summary>
/// <remarks>
/// Only <c>ok</c> carries an image. <c>locked</c>, <c>held</c>, <c>busy</c> and <c>unavailable</c>
/// are real answers: the host captured nothing, and the phone decides what to draw.
/// </remarks>
public sealed record DesktopPeekResponse
{
    /// <summary>One of <c>DesktopPeekValidation.States</c>.</summary>
    public string State { get; init; } = string.Empty;

    /// <summary>Base64 of an opaque JPEG, present only when <see cref="State"/> is <c>ok</c>.</summary>
    public string? JpegBase64 { get; init; }

    /// <summary>Image width in pixels, 0 when there is no image.</summary>
    public int Width { get; init; }

    /// <summary>Image height in pixels, 0 when there is no image.</summary>
    public int Height { get; init; }
}
