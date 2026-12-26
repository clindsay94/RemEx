namespace Remex.Desktop.Services.PhoneScreen;

/// <summary>
/// Which string the phone window shows when a session ends, from its machine <c>EndReason</c> code
/// (the code-to-text table in <c>docs/specs/phone-window-contract.md</c>).
/// </summary>
public static class PhoneEndReasonText
{
    public const string ReadyKey = "PhoneWindow_Ready";
    public const string FfmpegMissingWindowsKey = "PhoneWindow_FfmpegMissingWindows";
    public const string FfmpegMissingLinuxKey = "PhoneWindow_FfmpegMissingLinux";
    public const string DeclinedKey = "PhoneWindow_EndDeclined";
    public const string BusyKey = "PhoneWindow_EndBusy";
    public const string UnsupportedKey = "PhoneWindow_EndUnsupported";
    public const string LockedKey = "PhoneWindow_EndLocked";
    public const string BatteryKey = "PhoneWindow_EndBattery";
    public const string ThermalKey = "PhoneWindow_EndThermal";
    public const string TimeoutKey = "PhoneWindow_EndTimeout";
    public const string DisconnectedKey = "PhoneWindow_EndDisconnected";
    public const string StoppedOnPhoneKey = "PhoneWindow_EndStoppedOnPhone";
    public const string IdleKey = "PhoneWindow_EndIdle";
    public const string FallbackKey = "PhoneWindow_EndOther";

    /// <summary>The FFmpeg-missing text for the platform RemEx is running on.</summary>
    public static string FfmpegMissingKey => OperatingSystem.IsWindows() ? FfmpegMissingWindowsKey : FfmpegMissingLinuxKey;

    /// <summary>
    /// The string key for <paramref name="reason"/>. Endings the PC asked for (<c>pc</c>, <c>closed</c>,
    /// <c>replaced</c>) show no message, so they give <see cref="ReadyKey"/>, the Ready state's own line.
    /// Codes are matched exactly, and anything unrecognised gets <see cref="FallbackKey"/>.
    /// </summary>
    public static string KeyFor(string? reason) => reason switch
    {
        "declined" => DeclinedKey,
        "busy" => BusyKey,
        "unsupported" => UnsupportedKey,
        "locked" => LockedKey,
        "battery" => BatteryKey,
        "thermal" => ThermalKey,
        "expired" or "timeout" => TimeoutKey,
        "disconnected" or "not_connected" => DisconnectedKey,
        "user" or "system" => StoppedOnPhoneKey,
        "idle" => IdleKey,
        "pc" or "closed" or "replaced" => ReadyKey,
        "decoder_missing" => FfmpegMissingKey,
        _ => FallbackKey,
    };
}
