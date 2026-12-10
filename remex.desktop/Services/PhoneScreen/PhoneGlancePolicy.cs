using Remex.Core.Guards;

namespace Remex.Desktop.Services.PhoneScreen;

public enum GlanceAction
{
    None,
    EnterGlance,
    RestorePreset,
    StopIdle,
}

/// <summary>What the caller should ask the phone for, at what frame rate and bitrate.</summary>
public readonly record struct GlanceStep(GlanceAction Action, int Fps, int BitrateKbps);

/// <summary>
/// Turns the stream down while nobody is looking at the phone window, and stops it when the window stays hidden.
/// </summary>
/// <remarks>
/// Not focused and not hovered for <see cref="UnattendedDelay"/> continuously enters glance (5 fps, a quarter of
/// the bitrate) once; hidden or minimized enters it at once. Focus or hover restores the preset, and the caller
/// also asks for a keyframe. Hidden for <see cref="IdleStopDelay"/> continuously stops the session. Nothing
/// happens unless the session is live. The caller re-calls <see cref="Update"/> after <see cref="DueIn"/>.
/// </remarks>
public sealed class PhoneGlancePolicy
{
    public static readonly TimeSpan UnattendedDelay = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan IdleStopDelay = TimeSpan.FromMinutes(5);
    public const int GlanceFps = 5;

    private readonly TimeProvider _time;
    private int _fps;
    private int _bitrateKbps;
    private bool _inGlance;
    private bool _presetChangedInGlance;
    private bool _stopped;
    private DateTimeOffset? _unattendedSince;
    private DateTimeOffset? _hiddenSince;

    public PhoneGlancePolicy(TimeProvider time)
    {
        _time = Guard.NotNull(time);
    }

    /// <summary>How long until the next <see cref="Update"/> could act on its own, or null when nothing is pending.</summary>
    public TimeSpan? DueIn { get; private set; }

    public void SetPreset(int fps, int bitrateKbps)
    {
        _fps = fps;
        _bitrateKbps = bitrateKbps;
        if (_inGlance)
            _presetChangedInGlance = true;
    }

    public GlanceStep Update(bool live, bool focused, bool hovered, bool hidden)
    {
        var now = _time.GetUtcNow();
        DueIn = null;

        if (!live)
        {
            _inGlance = false;
            _presetChangedInGlance = false;
            _stopped = false;
            _unattendedSince = null;
            _hiddenSince = null;
            return None;
        }

        if (hidden)
        {
            _unattendedSince = null;
            _hiddenSince ??= now;
            if (_stopped)
                return None;

            var hiddenFor = now - _hiddenSince.Value;
            if (hiddenFor >= IdleStopDelay)
            {
                _stopped = true;
                return new GlanceStep(GlanceAction.StopIdle, _fps, _bitrateKbps);
            }

            DueIn = IdleStopDelay - hiddenFor;
            return EnterGlanceIfNeeded();
        }

        _hiddenSince = null;

        if (focused || hovered)
        {
            _unattendedSince = null;
            if (!_inGlance)
                return None;

            _inGlance = false;
            _presetChangedInGlance = false;
            return new GlanceStep(GlanceAction.RestorePreset, _fps, _bitrateKbps);
        }

        _unattendedSince ??= now;
        if (_inGlance)
            return EnterGlanceIfNeeded();

        var unattendedFor = now - _unattendedSince.Value;
        if (unattendedFor >= UnattendedDelay)
            return EnterGlanceIfNeeded();

        DueIn = UnattendedDelay - unattendedFor;
        return None;
    }

    private static GlanceStep None => new(GlanceAction.None, 0, 0);

    private GlanceStep EnterGlanceIfNeeded()
    {
        if (_inGlance && !_presetChangedInGlance)
            return None;

        _inGlance = true;
        _presetChangedInGlance = false;
        var fps = _fps > 0 ? Math.Min(GlanceFps, _fps) : GlanceFps;
        return new GlanceStep(GlanceAction.EnterGlance, fps, _bitrateKbps / 4);
    }
}
