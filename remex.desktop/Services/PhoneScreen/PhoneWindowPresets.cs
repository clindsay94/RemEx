using Remex.Core.Services.PhoneScreen;

namespace Remex.Desktop.Services.PhoneScreen;

/// <summary>The three picture-quality choices, as the spec (§5) sizes them: long edge, fps and kbps.</summary>
public static class PhoneWindowPresets
{
    public const string Sharp = "Sharp";
    public const string Balanced = "Balanced";
    public const string BatterySaver = "BatterySaver";

    public static IReadOnlyList<string> All { get; } = [Sharp, Balanced, BatterySaver];

    /// <summary>The preset called <paramref name="name"/>; anything unknown is <see cref="Balanced"/>.</summary>
    public static PhoneScreenPreset For(string? name) => name switch
    {
        Sharp => new PhoneScreenPreset(1920, 60, 8000, WantsControl: true),
        BatterySaver => new PhoneScreenPreset(960, 15, 2000, WantsControl: true),
        _ => new PhoneScreenPreset(1280, 30, 4000, WantsControl: true),
    };

    /// <summary><paramref name="name"/> if it is one of <see cref="All"/>, else <see cref="Balanced"/>.</summary>
    public static string Normalise(string? name) => name is Sharp or BatterySaver ? name : Balanced;
}
