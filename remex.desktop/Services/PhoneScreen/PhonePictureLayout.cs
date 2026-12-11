namespace Remex.Desktop.Services.PhoneScreen;

/// <summary>The phone picture inside the video control: control size in DIP, picture size in pixels.</summary>
public readonly record struct PhonePicture(double ControlWidth, double ControlHeight, int PictureWidth, int PictureHeight);

/// <summary>
/// Where the picture is painted in the video control (uniform, centred, letterboxed). <c>VideoSurface</c> draws
/// through <see cref="TryGetRect"/> and the pointer mapper normalises through it, so the two cannot drift apart.
/// </summary>
public static class PhonePictureLayout
{
    /// <summary>The painted rectangle in control DIP, or false when there is nothing to paint.</summary>
    public static bool TryGetRect(in PhonePicture p, out double x, out double y, out double width, out double height)
    {
        x = y = width = height = 0;
        if (p.PictureWidth <= 0 || p.PictureHeight <= 0)
            return false;

        var scale = Math.Min(p.ControlWidth / p.PictureWidth, p.ControlHeight / p.PictureHeight);
        if (!double.IsFinite(scale) || scale <= 0)
            return false;

        width = p.PictureWidth * scale;
        height = p.PictureHeight * scale;
        x = (p.ControlWidth - width) / 2;
        y = (p.ControlHeight - height) / 2;
        return true;
    }

    /// <summary>
    /// A control point as 0..1 of the picture, origin top-left. Outside the picture it is clamped to the edge
    /// when <paramref name="clamp"/> is set, otherwise refused.
    /// </summary>
    public static bool TryNormalise(in PhonePicture p, double px, double py, bool clamp, out double nx, out double ny)
    {
        nx = ny = 0;
        if (!double.IsFinite(px) || !double.IsFinite(py) || !TryGetRect(p, out var x, out var y, out var width, out var height))
            return false;

        var fx = (px - x) / width;
        var fy = (py - y) / height;
        if (!clamp && (fx is < 0 or > 1 || fy is < 0 or > 1))
            return false;

        nx = Math.Clamp(fx, 0, 1);
        ny = Math.Clamp(fy, 0, 1);
        return true;
    }
}
