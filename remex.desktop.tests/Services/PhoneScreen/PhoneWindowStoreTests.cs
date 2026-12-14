using FluentAssertions;
using Remex.Desktop.Services.PhoneScreen;

namespace Remex.Desktop.Tests.Services.PhoneScreen;

public sealed class PhoneWindowStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;

    public PhoneWindowStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "remex-phone-window-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "phone_window.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private PhoneWindowStore Store() => new(_path);

    [Theory]
    [InlineData("{ this is not json")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{\"preset\": null, \"hotkey\": null, \"phones\": null}")]
    public async Task ACorruptFileLoadsDefaults(string contents)
    {
        await File.WriteAllTextAsync(_path, contents);

        var loaded = await Store().LoadAsync();

        loaded.Preset.Should().Be("Balanced");
        loaded.HotkeyEnabled.Should().BeTrue();
        loaded.Hotkey.Should().Be("Ctrl+Alt+P");
        loaded.Phones.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public async Task AMissingFileLoadsDefaults()
    {
        var loaded = await Store().LoadAsync();

        loaded.Should().BeEquivalentTo(new PhoneWindowSettings());
    }

    [Fact]
    public async Task BoundsRoundTripPerPhone()
    {
        var settings = new PhoneWindowSettings
        {
            Preset = "Sharp",
            HotkeyEnabled = false,
            Hotkey = "Ctrl+Shift+F9",
            LastPhoneClientId = "phone-b",
            Phones = new Dictionary<string, PhoneWindowBounds>
            {
                ["phone-a"] = new(-1500, 120, 380, 820, IsPinned: false),
                ["phone-b"] = new(900, 40, 420, 910, IsPinned: true),
            },
        };

        await Store().SaveAsync(settings);
        var loaded = await Store().LoadAsync();

        loaded.Preset.Should().Be("Sharp");
        loaded.HotkeyEnabled.Should().BeFalse("false is the bool default, so this catches a dropped property");
        loaded.Hotkey.Should().Be("Ctrl+Shift+F9");
        loaded.LastPhoneClientId.Should().Be("phone-b");
        loaded.Phones.Should().HaveCount(2);
        loaded.Phones["phone-a"].Should().Be(settings.Phones["phone-a"]);
        loaded.Phones["phone-b"].Should().Be(settings.Phones["phone-b"]);
    }

    [Fact]
    public async Task SaveNeverThrows()
    {
        // The caller is a debounced timer tick (async void); an exception escaping it ends the process.
        var store = new PhoneWindowStore(Path.Combine(_dir, "no-such-folder", "phone_window.json"));

        var exception = await Record.ExceptionAsync(() => store.SaveAsync(new PhoneWindowSettings()));

        exception.Should().BeNull();
    }

    [Fact]
    public async Task MouseButtonsAndScreenOnlyRoundTrip()
    {
        var settings = new PhoneWindowSettings
        {
            ScreenOnly = true,
            MouseButtons = new PhoneMouseButtons
            {
                Right = PhoneMouseAction.Search,
                Middle = PhoneMouseAction.Nothing,
                XButton1 = PhoneMouseAction.Notifications,
                XButton2 = PhoneMouseAction.LongPress,
            },
        };

        await Store().SaveAsync(settings);
        var json = await File.ReadAllTextAsync(_path);
        var loaded = await Store().LoadAsync();

        loaded.ScreenOnly.Should().BeTrue();
        loaded.MouseButtons.Should().Be(settings.MouseButtons);
        json.Should().Contain("\"right\": \"search\"", "actions are written by name, so a reordered enum never remaps them");
    }

    [Theory]
    [InlineData("{\"mouseButtons\": {\"right\": \"teleport\", \"middle\": \"back\"}}")]
    [InlineData("{\"mouseButtons\": {\"right\": 42, \"middle\": \"back\"}}")]
    [InlineData("{\"mouseButtons\": {\"right\": null, \"middle\": \"back\"}}")]
    public async Task AnActionThisVersionDoesNotKnowFallsBackToTheDefault(string contents)
    {
        await File.WriteAllTextAsync(_path, contents);

        var loaded = await Store().LoadAsync();

        loaded.MouseButtons.Should().Be(new PhoneMouseButtons { Middle = PhoneMouseAction.Back });
    }

    [Fact]
    public async Task AFileFromBeforeMouseButtonsLoadsTheDefaults()
    {
        await File.WriteAllTextAsync(_path, "{\"preset\": \"Sharp\", \"mouseButtons\": null}");

        var loaded = await Store().LoadAsync();

        loaded.MouseButtons.Should().Be(new PhoneMouseButtons());
        loaded.ScreenOnly.Should().BeFalse();
    }
}
