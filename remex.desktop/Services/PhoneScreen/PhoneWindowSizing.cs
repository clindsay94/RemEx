using Avalonia;

namespace Remex.Desktop.Services.PhoneScreen;

/// <summary>The edge or corner a live resize drags; the values are Win32's <c>WMSZ_*</c>.</summary>
public enum PhoneSizingEdge
{
    Left = 1,
    Right = 2,
    Top = 3,
    TopLeft = 4,
    TopRight = 5,
    Bottom = 6,
    BottomLeft = 7,
    BottomRight = 8,
}

/// <summary>Keeps the phone window's picture at the phone's aspect while the window is resized.</summary>
public static class PhoneWindowSizing
{
    /// <summary><see cref="Fit(Size, double, bool, Size, Size, Size)"/> with chrome above the picture only.</summary>
    public static Size Fit(Size requested, double aspect, bool widthLed, double chromeHeight, Size min, Size max) =>
        Fit(requested, aspect, widthLed, new Size(0, chromeHeight), min, max);

    /// <summary>
    /// The window size nearest <paramref name="requested"/> whose picture area (the size less
    /// <paramref name="chrome"/>) has <paramref name="aspect"/>. When <paramref name="min"/> and <paramref name="max"/>
    /// disagree, <paramref name="max"/> wins, so a rotation mid-drag can never push the window past the work area.
    /// </summary>
    /// <param name="requested">The size the drag asked for, in logical units.</param>
    /// <param name="aspect">The video's Width:Height.</param>
    /// <param name="widthLed">True when the drag moved a vertical edge, so the width drives the height.</param>
    /// <param name="chrome">What does not follow the aspect: the bezel, toolbar and navigation row.</param>
    public static Size Fit(Size requested, double aspect, bool widthLed, Size chrome, Size min, Size max)
    {
        var chromeWidth = double.IsFinite(chrome.Width) && chrome.Width > 0 ? chrome.Width : 0;
        var chromeHeight = double.IsFinite(chrome.Height) && chrome.Height > 0 ? chrome.Height : 0;

        if (!double.IsFinite(aspect) || aspect <= 0)
        {
            return new Size(
                ClampMaxWins(requested.Width, min.Width, max.Width),
                ClampMaxWins(requested.Height, min.Height, max.Height));
        }

        var width = widthLed ? requested.Width : ((requested.Height - chromeHeight) * aspect) + chromeWidth;
        if (!double.IsFinite(width))
            width = 0;

        var lowest = Math.Max(Math.Max(min.Width, ((min.Height - chromeHeight) * aspect) + chromeWidth), chromeWidth + 1);
        var highest = Math.Max(0, Math.Min(max.Width, ((max.Height - chromeHeight) * aspect) + chromeWidth));
        width = ClampMaxWins(width, lowest, highest);

        return new Size(width, (Math.Max(0, width - chromeWidth) / aspect) + chromeHeight);
    }

    /// <summary>
    /// The outer rect a live edge drag gets (Win32's <c>WM_SIZING</c>): <paramref name="proposed"/> moved to the
    /// picture's aspect, with the dragged edge or corner following the pointer and the opposite one staying put.
    /// </summary>
    /// <param name="proposed">The outer rect the drag asks for, in physical pixels.</param>
    /// <param name="scaling">Physical pixels per logical unit.</param>
    /// <param name="frame">Outer size less client size, logical.</param>
    /// <param name="chrome">Client size that does not follow the aspect, logical.</param>
    /// <param name="min">The smallest client size, logical.</param>
    /// <param name="max">The largest client size, logical.</param>
    public static PixelRect Sizing(
        PixelRect proposed, PhoneSizingEdge edge, double scaling, double aspect, Size frame, Size chrome, Size min, Size max)
    {
        var s = double.IsFinite(scaling) && scaling > 0 ? scaling : 1;
        var requested = new Size(
            Math.Max(0, (proposed.Width / s) - frame.Width),
            Math.Max(0, (proposed.Height / s) - frame.Height));

        bool widthLed;
        switch (edge)
        {
            case PhoneSizingEdge.Left or PhoneSizingEdge.Right:
                widthLed = true;
                break;
            case PhoneSizingEdge.Top or PhoneSizingEdge.Bottom:
                widthLed = false;
                break;
            default:
                // A corner goes to the point on the aspect line nearest the pointer, so neither axis wins outright
                // and the window never runs ahead of the pointer only to snap back on the next step.
                widthLed = true;
                if (double.IsFinite(aspect) && aspect > 0)
                {
                    var pictureWidth = requested.Width - chrome.Width;
                    var pictureHeight = requested.Height - chrome.Height;
                    var nearest = (pictureWidth + (pictureHeight / aspect)) / (1 + (1 / (aspect * aspect)));
                    requested = requested.WithWidth(nearest + chrome.Width);
                }

                break;
        }

        var fit = Fit(requested, aspect, widthLed, chrome, min, max);
        var width = (int)Math.Round((fit.Width + frame.Width) * s);
        var height = (int)Math.Round((fit.Height + frame.Height) * s);

        var anchorsRight = edge is PhoneSizingEdge.Left or PhoneSizingEdge.TopLeft or PhoneSizingEdge.BottomLeft;
        var anchorsBottom = edge is PhoneSizingEdge.Top or PhoneSizingEdge.TopLeft or PhoneSizingEdge.TopRight;
        var x = anchorsRight ? proposed.Right - width : proposed.X;
        var y = anchorsBottom ? proposed.Bottom - height : proposed.Y;
        return new PixelRect(x, y, width, height);
    }

    private static double ClampMaxWins(double value, double low, double high)
    {
        if (!double.IsFinite(value))
            value = low;

        return Math.Min(Math.Max(value, low), high);
    }
}
