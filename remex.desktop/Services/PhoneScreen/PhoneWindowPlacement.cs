using Avalonia;

namespace Remex.Desktop.Services.PhoneScreen;

/// <summary>Decides where the phone window opens, against the screens that exist right now.</summary>
public static class PhoneWindowPlacement
{
    /// <summary>How much of the window must remain on some screen, each axis, before the saved spot is kept.</summary>
    public const double MinVisible = 100;

    /// <summary>The fallback window's height as a share of the primary work area's height.</summary>
    public const double FallbackHeightShare = 0.7;

    private const double DefaultAspect = 9.0 / 19.5;

    /// <summary>
    /// The saved bounds if at least <see cref="MinVisible"/> pixels of them still land on some work area,
    /// else a window centred on the primary at <see cref="FallbackHeightShare"/> of its height. Never null;
    /// <see cref="PhoneWindowBounds.IsPinned"/> survives the fallback.
    /// </summary>
    /// <param name="workingAreas">Every screen's work area, in PHYSICAL pixels.</param>
    /// <param name="primaryWorkingArea">The primary screen's work area, in PHYSICAL pixels.</param>
    /// <param name="primaryScaling">Physical pixels per logical unit on the primary.</param>
    /// <param name="aspect">The video's Width:Height.</param>
    public static PhoneWindowBounds Resolve(
        PhoneWindowBounds? saved,
        IReadOnlyList<PixelRect> workingAreas,
        PixelRect primaryWorkingArea,
        double primaryScaling,
        double aspect)
    {
        ArgumentNullException.ThrowIfNull(workingAreas);

        if (saved is not null && IsUsable(saved) && IsVisibleOnAny(saved, workingAreas))
            return saved;

        var scaling = double.IsFinite(primaryScaling) && primaryScaling > 0 ? primaryScaling : 1.0;
        var ratio = double.IsFinite(aspect) && aspect > 0 ? aspect : DefaultAspect;
        var height = primaryWorkingArea.Height * FallbackHeightShare / scaling;
        var width = height * ratio;
        var position = TrayPlacement.Center(primaryWorkingArea, width, height, scaling);
        return new PhoneWindowBounds(position.X, position.Y, width, height, saved?.IsPinned ?? false);
    }

    private static bool IsUsable(PhoneWindowBounds bounds) =>
        double.IsFinite(bounds.X) && double.IsFinite(bounds.Y)
        && double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height)
        && bounds.Width > 0 && bounds.Height > 0;

    // The size is logical and the areas physical. The saved screen's scaling is unknown, and at 100% or
    // more the logical size is the smallest the window can be, so this errs towards falling back.
    private static bool IsVisibleOnAny(PhoneWindowBounds bounds, IReadOnlyList<PixelRect> workingAreas)
    {
        foreach (var area in workingAreas)
        {
            var overlapX = Math.Min(bounds.X + bounds.Width, area.X + area.Width) - Math.Max(bounds.X, area.X);
            var overlapY = Math.Min(bounds.Y + bounds.Height, area.Y + area.Height) - Math.Max(bounds.Y, area.Y);
            if (overlapX >= MinVisible && overlapY >= MinVisible)
                return true;
        }

        return false;
    }
}
