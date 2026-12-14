using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Remex.Core.Guards;
using Remex.Desktop.Services;
using Remex.Desktop.Services.Hotkeys;

namespace Remex.Desktop.ViewModels;

/// <summary>The phone window's card on the Remote desktop page: open it, its quality and pin, and the shortcut.</summary>
/// <remarks>
/// Settings go through <see cref="PhoneWindowViewModel.UpdateSettings"/>, so the window and the card share one
/// writer of <c>phone_window.json</c>. A shortcut another app already holds is said in the card, never swallowed
/// (spec §6.3), and the previous shortcut is put back so the person is never left with none.
/// </remarks>
public sealed partial class PhoneWindowCardViewModel : ObservableObject, IDisposable
{
    private const string CaptureKey = "PhoneWindow_ShortcutCapture";
    private const string InUseKey = "PhoneWindow_ShortcutInUse";
    private const string LinuxKey = "PhoneWindow_ShortcutLinux";

    private readonly IGlobalHotkeyService _hotkeys;
    private readonly Action _openWindow;
    private bool _applying;

    public PhoneWindowCardViewModel(PhoneWindowViewModel window, IGlobalHotkeyService hotkeys, Action openWindow)
    {
        Window = Guard.NotNull(window);
        _hotkeys = Guard.NotNull(hotkeys);
        _openWindow = Guard.NotNull(openWindow);
        HotkeyText = window.Settings.Hotkey;
        LocalizationService.Instance.PropertyChanged += OnLocaleChanged;
    }

    /// <summary>The window's view-model, for the quality list and "Keep on top".</summary>
    public PhoneWindowViewModel Window { get; }

    public bool HotkeyAvailable => _hotkeys.IsAvailable;

    [ObservableProperty]
    private bool _hotkeyEnabled;

    [ObservableProperty]
    private string _hotkeyText = string.Empty;

    [ObservableProperty]
    private bool _isCapturing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(ShowStatus))]
    private string? _statusKey;

    public string StatusText => StatusKey is null ? string.Empty : LocalizationService.Instance[StatusKey];

    public bool ShowStatus => StatusKey is not null;

    /// <summary>Registers the saved shortcut. Call once the window's settings have loaded.</summary>
    public void ApplySavedShortcut()
    {
        var settings = Window.Settings;
        _applying = true;
        try
        {
            HotkeyEnabled = settings.HotkeyEnabled && HotkeyAvailable;
            HotkeyText = settings.Hotkey;
        }
        finally
        {
            _applying = false;
        }

        if (!HotkeyAvailable)
        {
            StatusKey = LinuxKey;
            return;
        }

        Register(settings.HotkeyEnabled ? Parse(settings.Hotkey) : null);
    }

    /// <summary>The key combination pressed while capturing. False when it could not be registered.</summary>
    public bool CaptureShortcut(HotkeyGesture gesture)
    {
        IsCapturing = false;
        var result = _hotkeys.Apply(gesture);
        if (result == HotkeyRegistration.Registered)
        {
            var text = gesture.Format();
            Window.UpdateSettings(s => s with { Hotkey = text, HotkeyEnabled = true });
            _applying = true;
            try
            {
                HotkeyEnabled = true;
                HotkeyText = text;
            }
            finally
            {
                _applying = false;
            }

            StatusKey = null;
            return true;
        }

        StatusKey = KeyFor(result);
        if (HotkeyEnabled && Parse(Window.Settings.Hotkey) is { } previous)
            _hotkeys.Apply(previous);

        return false;
    }

    /// <summary>Esc while capturing: keep the shortcut as it was.</summary>
    public void CancelCapture()
    {
        IsCapturing = false;
        StatusKey = null;
    }

    public void Dispose() => LocalizationService.Instance.PropertyChanged -= OnLocaleChanged;

    [RelayCommand]
    private void Open() => _openWindow();

    [RelayCommand(CanExecute = nameof(HotkeyAvailable))]
    private void ChangeShortcut()
    {
        IsCapturing = true;
        StatusKey = CaptureKey;
    }

    partial void OnHotkeyEnabledChanged(bool value)
    {
        if (_applying)
            return;

        Window.UpdateSettings(s => s with { HotkeyEnabled = value });
        Register(value ? Parse(Window.Settings.Hotkey) : null);
    }

    private void Register(HotkeyGesture? gesture) => StatusKey = KeyFor(_hotkeys.Apply(gesture));

    private static string? KeyFor(HotkeyRegistration result) => result switch
    {
        HotkeyRegistration.InUseByAnotherApp => InUseKey,
        HotkeyRegistration.NotAvailable => LinuxKey,
        _ => null,
    };

    private static HotkeyGesture? Parse(string? text) => HotkeyGesture.TryParse(text, out var gesture) ? gesture : null;

    private void OnLocaleChanged(object? sender, PropertyChangedEventArgs e) => OnPropertyChanged(nameof(StatusText));
}
