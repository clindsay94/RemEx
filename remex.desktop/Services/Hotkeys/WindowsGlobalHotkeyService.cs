using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Remex.Core.Logging;

namespace Remex.Desktop.Services.Hotkeys;

/// <summary>
/// The phone window's shortcut through <c>RegisterHotKey</c>, on a message-only window this service owns.
/// </summary>
/// <remarks>
/// <para>
/// <b>ITS OWN THREAD AND WINDOW, NEVER THE MAIN WINDOW'S.</b> A hotkey belongs to the thread that registered
/// it and arrives as <c>WM_HOTKEY</c> on that thread's queue, and RemEx can run tray-only with no main window
/// at all. The pump copies <c>WtsSessionStateSource</c> in remex.agent (which this project cannot reference):
/// a unique window class per instance, created and unregistered on the pump thread.
/// </para>
/// <para>
/// <c>Apply</c> posts <c>WM_APP</c> and waits, so registering and unregistering always happen on the thread
/// that owns the hotkey. <c>MOD_NOREPEAT</c> keeps a held shortcut from firing repeatedly.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class WindowsGlobalHotkeyService : IGlobalHotkeyService
{
    private const uint WmClose = 0x0010;
    private const uint WmDestroy = 0x0002;
    private const uint WmHotkey = 0x0312;
    private const uint WmApp = 0x8000;
    private const uint ModNoRepeat = 0x4000;
    private const int ErrorHotkeyAlreadyRegistered = 1409;
    private const int HotkeyId = 1;
    private static readonly IntPtr HwndMessage = new(-3);
    private static readonly TimeSpan ApplyTimeout = TimeSpan.FromSeconds(5);

    private readonly object _gate = new();
    private readonly WndProc _wndProc;
    private readonly ManualResetEventSlim _applied = new(false);
    private Thread? _thread;
    private int _threadId;
    private volatile IntPtr _hwnd;
    private bool _registered;
    private bool _disposed;
    private HotkeyGesture? _pending;
    private volatile HotkeyRegistration _status = HotkeyRegistration.Disabled;

    public WindowsGlobalHotkeyService()
    {
        // Held in a field for the life of the window: a collected delegate behind a registered window
        // procedure crashes the process on the next message.
        _wndProc = WindowProcedure;
    }

    public bool IsAvailable => true;

    public HotkeyRegistration Status => _status;

    public event EventHandler? Pressed;

    public HotkeyRegistration Apply(HotkeyGesture? gesture)
    {
        // A Pressed handler runs on the pump thread; posting to ourselves and waiting would deadlock.
        if (_threadId != 0 && Environment.CurrentManagedThreadId == _threadId)
            return ApplyOnPumpThread(gesture);

        lock (_gate)
        {
            if (_disposed || !EnsurePump())
                return _status = HotkeyRegistration.NotAvailable;

            _pending = gesture;
            _applied.Reset();
            if (!PostMessageW(_hwnd, WmApp, IntPtr.Zero, IntPtr.Zero) || !_applied.Wait(ApplyTimeout))
            {
                InMemoryLogSink.Append(LogLevel.Warning, "Hotkeys", "The shortcut thread did not answer.", null);
                return _status = HotkeyRegistration.NotAvailable;
            }

            return _status;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            var hwnd = _hwnd;
            if (hwnd != IntPtr.Zero)
                PostMessageW(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);

            _thread?.Join(TimeSpan.FromSeconds(2));
            _thread = null;
            _status = HotkeyRegistration.Disabled;
        }

        _applied.Dispose();
    }

    private bool EnsurePump()
    {
        if (_thread is not null)
            return _hwnd != IntPtr.Zero;

        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() => Pump(ready))
        {
            IsBackground = true,
            Name = "RemEx global shortcut",
        };
        _thread.Start();
        ready.Task.Wait(ApplyTimeout);
        return _hwnd != IntPtr.Zero;
    }

    private void Pump(TaskCompletionSource ready)
    {
        (string Name, IntPtr Instance)? classToUnregister = null;
        try
        {
            _threadId = Environment.CurrentManagedThreadId;
            var className = "RemExGlobalHotkey_" + Guid.NewGuid().ToString("N");
            var instance = GetModuleHandleW(null);
            var windowClass = new WndClassEx
            {
                Size = (uint)Marshal.SizeOf<WndClassEx>(),
                WndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                Instance = instance,
                ClassName = className,
            };

            if (RegisterClassExW(ref windowClass) == 0)
            {
                InMemoryLogSink.Append(LogLevel.Warning, "Hotkeys",
                    $"Could not register the shortcut window class (error {Marshal.GetLastWin32Error()}).", null);
                return;
            }

            classToUnregister = (className, instance);
            var hwnd = CreateWindowExW(0, className, string.Empty, 0, 0, 0, 0, 0, HwndMessage, IntPtr.Zero, instance, IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                InMemoryLogSink.Append(LogLevel.Warning, "Hotkeys",
                    $"Could not create the shortcut window (error {Marshal.GetLastWin32Error()}).", null);
                return;
            }

            _hwnd = hwnd;
            ready.TrySetResult();

            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        catch (Exception ex)
        {
            InMemoryLogSink.Append(LogLevel.Warning, "Hotkeys", "The shortcut thread failed.", ex);
        }
        finally
        {
            _hwnd = IntPtr.Zero;
            if (classToUnregister is { } registered)
                UnregisterClassW(registered.Name, registered.Instance);

            ready.TrySetResult();
            GC.KeepAlive(_wndProc);
        }
    }

    private HotkeyRegistration ApplyOnPumpThread(HotkeyGesture? gesture)
    {
        var hwnd = _hwnd;
        if (_registered)
        {
            UnregisterHotKey(hwnd, HotkeyId);
            _registered = false;
        }

        if (gesture is not { } wanted)
            return _status = HotkeyRegistration.Disabled;

        if (hwnd == IntPtr.Zero || !wanted.TryToWin32(out var modifiers, out var virtualKey))
            return _status = HotkeyRegistration.NotAvailable;

        if (RegisterHotKey(hwnd, HotkeyId, modifiers | ModNoRepeat, virtualKey))
        {
            _registered = true;
            return _status = HotkeyRegistration.Registered;
        }

        var error = Marshal.GetLastWin32Error();
        if (error == ErrorHotkeyAlreadyRegistered)
            return _status = HotkeyRegistration.InUseByAnotherApp;

        InMemoryLogSink.Append(LogLevel.Warning, "Hotkeys", $"RegisterHotKey failed (error {error}).", null);
        return _status = HotkeyRegistration.NotAvailable;
    }

    private IntPtr WindowProcedure(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        switch (message)
        {
            case WmApp:
                try
                {
                    ApplyOnPumpThread(_pending);
                }
                finally
                {
                    _applied.Set();
                }

                return IntPtr.Zero;

            case WmHotkey when wParam.ToInt32() == HotkeyId:
                try
                {
                    Pressed?.Invoke(this, EventArgs.Empty);
                }
                catch (Exception ex)
                {
                    InMemoryLogSink.Append(LogLevel.Warning, "Hotkeys", "A shortcut handler failed.", ex);
                }

                return IntPtr.Zero;

            case WmClose:
                if (_registered)
                {
                    UnregisterHotKey(hwnd, HotkeyId);
                    _registered = false;
                }

                DestroyWindow(hwnd);
                return IntPtr.Zero;

            case WmDestroy:
                PostQuitMessage(0);
                return IntPtr.Zero;
        }

        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    private delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint Size;
        public uint Style;
        public IntPtr WndProc;
        public int ClassExtra;
        public int WindowExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;
        public string? MenuName;
        public string ClassName;
        public IntPtr IconSmall;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int PointX;
        public int PointY;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WndClassEx windowClass);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClassW(string className, IntPtr instance);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(
        uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Msg msg, IntPtr hwnd, uint filterMin, uint filterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Msg msg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref Msg msg);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int exitCode);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);
}
