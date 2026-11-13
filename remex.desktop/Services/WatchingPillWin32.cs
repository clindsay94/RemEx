using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Remex.Core.Logging;

namespace Remex.Desktop.Services;

/// <summary>
/// The Win32 half of the watching pill (RemEx-vvzv5) and border (RemEx-ntn1d): never activate, stay
/// out of Alt+Tab, and keep both out of the phone's own stream. The border is also click-through.
/// </summary>
/// <remarks>
/// <para>
/// <c>WDA_EXCLUDEFROMCAPTURE</c> (0x11), NEVER <c>WDA_MONITOR</c>: MONITOR paints a black rectangle
/// into every capture instead of leaving the pill out, which would put a black bar in the stream.
/// EXCLUDEFROMCAPTURE needs Windows 10 2004 or later; on older builds the call fails, is logged once,
/// and the pill keeps showing (visible in the stream).
/// </para>
/// <para>
/// <c>REMEX_WATCHING_PILL_CAPTURABLE=1</c> skips the affinity so <c>ui-verify</c>, which photographs
/// the screen with <c>CopyFromScreen</c>, can see the pill.
/// </para>
/// </remarks>
public static class WatchingPillWin32
{
    /// <summary>Environment switch that leaves the pill capturable, for screenshots.</summary>
    public const string CapturableEnvironmentVariable = "REMEX_WATCHING_PILL_CAPTURABLE";

    internal const int GWL_EXSTYLE = -20;
    internal const long WS_EX_TRANSPARENT = 0x00000020;
    internal const long WS_EX_TOOLWINDOW = 0x00000080;
    internal const long WS_EX_LAYERED = 0x00080000;
    internal const long WS_EX_NOACTIVATE = 0x08000000;
    internal const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    internal const int QUNS_BUSY = 2;
    internal const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
    internal const int QUNS_PRESENTATION_MODE = 4;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint LWA_ALPHA = 0x00000002;

    private static bool s_affinityFailureLogged;
    private static bool s_styleFailureLogged;
    private static bool s_borderAffinityFailureLogged;
    private static bool s_borderStyleFailureLogged;

    /// <summary>The extended style the pill runs with, given the one Avalonia created it with.</summary>
    public static long PillExStyle(long current) => current | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;

    /// <summary>
    /// The extended style a watching-border strip runs with (RemEx-ntn1d): the pill's, plus fully
    /// click-through, because the strips lie over scrollbars, hot corners and resize grips.
    /// </summary>
    public static long BorderExStyle(long current) => PillExStyle(current) | WS_EX_LAYERED | WS_EX_TRANSPARENT;

    /// <summary>
    /// Whether a layered window needs its constant alpha set: one that only became layered because we
    /// added the bit paints nothing until it is. One Avalonia made layered itself is left to Avalonia.
    /// </summary>
    public static bool NeedsLayeredAlpha(long before, long after) =>
        (before & WS_EX_LAYERED) == 0 && (after & WS_EX_LAYERED) != 0;

    /// <summary>Whether the border hides for this <c>SHQueryUserNotificationState</c> result: a full-screen app, game or presentation.</summary>
    public static bool HidesBorder(int notificationState) =>
        notificationState is QUNS_BUSY or QUNS_RUNNING_D3D_FULL_SCREEN or QUNS_PRESENTATION_MODE;

    /// <summary>Whether the capture exclusion should be applied, given the environment switch's value.</summary>
    public static bool ShouldExcludeFromCapture(string? capturableSwitch) =>
        !string.Equals(capturableSwitch?.Trim(), "1", StringComparison.Ordinal);

    /// <summary>Applies the pill's styles and capture exclusion to a live window. Never throws.</summary>
    [SupportedOSPlatform("windows")]
    public static void Apply(IntPtr hwnd)
    {
        try
        {
            ApplyCore(hwnd, PillExStyle, "viewing pill", ref s_styleFailureLogged, ref s_affinityFailureLogged);
        }
        catch (Exception ex)
        {
            InMemoryLogSink.Append(LogLevel.Warning, "Watching", "Setting up the viewing pill window failed", ex);
        }
    }

    /// <summary>Applies a border strip's click-through styles and capture exclusion to a live window. Never throws.</summary>
    [SupportedOSPlatform("windows")]
    public static void ApplyBorder(IntPtr hwnd)
    {
        try
        {
            ApplyCore(hwnd, BorderExStyle, "viewing border", ref s_borderStyleFailureLogged, ref s_borderAffinityFailureLogged);
        }
        catch (Exception ex)
        {
            InMemoryLogSink.Append(LogLevel.Warning, "Watching", "Setting up the viewing border window failed", ex);
        }
    }

    /// <summary>Whether a full-screen app, game or presentation is in front. False when it cannot tell.</summary>
    [SupportedOSPlatform("windows")]
    public static bool IsFullScreenAppInFront()
    {
        try
        {
            return SHQueryUserNotificationState(out var state) >= 0 && HidesBorder(state);
        }
        catch (Exception)
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ApplyCore(
        IntPtr hwnd, Func<long, long> style, string what, ref bool styleFailureLogged, ref bool affinityFailureLogged)
    {
        if (hwnd == IntPtr.Zero) return;

        var current = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        var wanted = style(current);
        if (wanted != current)
        {
            Marshal.SetLastPInvokeError(0);
            var previous = SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(wanted));
            var error = Marshal.GetLastPInvokeError();
            if (previous == IntPtr.Zero && error != 0)
                LogOnce(ref styleFailureLogged, $"Could not set up the {what} window's styles (Win32 error {error})");
            if (NeedsLayeredAlpha(current, wanted))
                SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }

        if (!ShouldExcludeFromCapture(Environment.GetEnvironmentVariable(CapturableEnvironmentVariable)))
            return;

        if (!SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE))
        {
            LogOnce(ref affinityFailureLogged,
                $"Could not keep the {what} out of the stream (Win32 error {Marshal.GetLastPInvokeError()}); it will show on the phone too");
        }
    }

    private static void LogOnce(ref bool logged, string message)
    {
        if (logged) return;
        logged = true;
        InMemoryLogSink.Append(LogLevel.Warning, "Watching", message, null);
    }

    [SupportedOSPlatform("windows")]
    private static IntPtr GetWindowLongPtr(IntPtr hwnd, int index) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, index) : new IntPtr(GetWindowLong32(hwnd, index));

    [SupportedOSPlatform("windows")]
    private static IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value) =>
        IntPtr.Size == 8
            ? SetWindowLongPtr64(hwnd, index, value)
            : new IntPtr(SetWindowLong32(hwnd, index, value.ToInt32()));

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hwnd, int index, IntPtr value);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint colorKey, byte alpha, uint flags);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);
}
