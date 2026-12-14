using System.Text.Json;
using Microsoft.Extensions.Logging;
using Remex.Core.Logging;
using Remex.Core.Services;

namespace Remex.Desktop.Services.PhoneScreen;

/// <summary>Persists <see cref="PhoneWindowSettings"/> as <c>phone_window.json</c>.</summary>
/// <remarks>
/// Same shape as <see cref="TrayFlyoutLayoutStore"/>: the path resolves through <see cref="RemexDataPaths"/>,
/// writes are staged, and saved bounds are not judged here, because the screens can change between this
/// load and the moment the window uses them (<see cref="PhoneWindowPlacement"/> does that).
/// </remarks>
public sealed class PhoneWindowStore
{
    private const string FileName = "phone_window.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string _configPath;

    public PhoneWindowStore()
    {
        var legacyFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Remex");
        var baseFolder = RemexDataPaths.ResolveDirectory(legacyFolder);
        RemexDataPaths.TryMigrateWindowsFile(FileName);
        _configPath = Path.Combine(baseFolder, FileName);
        RemexDataPaths.SweepStagingOrphans(_configPath);
    }

    /// <summary>Test seam: point the store at an explicit file.</summary>
    internal PhoneWindowStore(string configPath) => _configPath = configPath;

    /// <summary>Reads the settings; a missing or unreadable file gives the defaults.</summary>
    public async Task<PhoneWindowSettings> LoadAsync()
    {
        if (!File.Exists(_configPath))
            return new PhoneWindowSettings();

        try
        {
            var json = await File.ReadAllTextAsync(_configPath);
            return Normalise(JsonSerializer.Deserialize<PhoneWindowSettings>(json, JsonOptions));
        }
        catch (Exception ex)
        {
            InMemoryLogSink.Append(
                LogLevel.Warning, "PhoneWindow", "The phone window settings were unreadable; using defaults", ex);
            return new PhoneWindowSettings();
        }
    }

    /// <summary>Writes the settings, logging rather than throwing if the write fails.</summary>
    /// <remarks>
    /// NEVER THROWS: the caller is a debounced timer tick, an <c>async void</c> handler, and an exception
    /// escaping it takes the process down (RemEx-ajk3). Losing a window position is acceptable.
    /// </remarks>
    public async Task SaveAsync(PhoneWindowSettings settings)
    {
        try
        {
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            await RemexDataPaths.WriteAllTextAtomicAsync(_configPath, json);
        }
        catch (Exception ex)
        {
            InMemoryLogSink.Append(
                LogLevel.Warning, "PhoneWindow", "Could not persist the phone window settings", ex);
        }
    }

    // A hand-edited or truncated file can carry explicit nulls that the init defaults never see.
    private static PhoneWindowSettings Normalise(PhoneWindowSettings? loaded)
    {
        if (loaded is null)
            return new PhoneWindowSettings();

        var phones = new Dictionary<string, PhoneWindowBounds>(StringComparer.Ordinal);
        if (loaded.Phones is not null)
        {
            foreach (var (clientId, bounds) in loaded.Phones)
            {
                if (!string.IsNullOrWhiteSpace(clientId) && bounds is not null)
                    phones[clientId] = bounds;
            }
        }

        var paused = new HashSet<string>(StringComparer.Ordinal);
        if (loaded.ControlPausedPhones is not null)
        {
            foreach (var clientId in loaded.ControlPausedPhones)
            {
                if (!string.IsNullOrWhiteSpace(clientId))
                    paused.Add(clientId);
            }
        }

        return loaded with
        {
            Preset = string.IsNullOrWhiteSpace(loaded.Preset) ? PhoneWindowSettings.DefaultPreset : loaded.Preset,
            Hotkey = string.IsNullOrWhiteSpace(loaded.Hotkey) ? PhoneWindowSettings.DefaultHotkey : loaded.Hotkey,
            Phones = phones,
            ControlPausedPhones = paused,
            MouseButtons = loaded.MouseButtons?.Normalise() ?? new PhoneMouseButtons(),
        };
    }
}
