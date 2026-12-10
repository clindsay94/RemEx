using Avalonia;

namespace Remex.Desktop.Services.PhoneScreen;

/// <summary>Keeps the phone window's video area at the phone's aspect while the user resizes it.</summary>
public static class PhoneWindowSizing
{
    /// <summary>
    /// The window size nearest <paramref name="requested"/> whose video area (the height below the toolbar)
    /// has <paramref name="aspect"/>. When <paramref name="min"/> and <paramref name="max"/> disagree,
    /// <paramref name="max"/> wins, so a rotation mid-drag can never push the window past the work area.
    /// </summary>
    /// <param name="requested">The size the drag asked for, in logical units.</param>
    /// <param name="aspect">The video's Width:Height.</param>
    /// <param name="widthLed">True when the drag moved a vertical edge, so the width drives the height.</param>
    /// <param name="chromeHeight">The toolbar above the video, which does not follow the aspect.</param>
    public static Size Fit(Size requested, double aspect, bool widthLed, double chromeHeight, Size min, Size max)
    {
        var chrome = double.IsFinite(chromeHeight) && chromeHeight > 0 ? chromeHeight : 0;

        if (!double.IsFinite(aspect) || aspect <= 0)
        {
            return new Size(
                ClampMaxWins(requested.Width, min.Width, max.Width),
                ClampMaxWins(requested.Height, min.Height, max.Height));
        }

        var width = widthLed ? requested.Width : (requested.Height - chrome) * aspect;
        if (!double.IsFinite(width))
            width = 0;

        var lowest = Math.Max(min.Width, (min.Height - chrome) * aspect);
        var highest = Math.Max(0, Math.Min(max.Width, (max.Height - chrome) * aspect));
        width = ClampMaxWins(width, lowest, highest);

        return new Size(width, (width / aspect) + chrome);
    }

    private static double ClampMaxWins(double value, double low, double high)
    {
        if (!double.IsFinite(value))
            value = low;

        return Math.Min(Math.Max(value, low), high);
    }
}
