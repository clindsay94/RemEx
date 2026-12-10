using Avalonia.Controls;
using Avalonia.Threading;
using Remex.Core.Guards;
using Remex.Desktop.ViewModels;
using Remex.Desktop.Views;

namespace Remex.Desktop.Services.PhoneScreen;

/// <summary>Owns the one phone window: opens it, brings it forward, closes it. UI thread only.</summary>
/// <remarks>
/// The window is top-level and ownerless, like the routine countdown: after a <c>--minimized</c> logon start
/// <c>MainWindow</c> was never constructed, and an offer from the phone must still open it. The view-model
/// lives as long as the presenter, so the app can feed it phones, viewers and offers while no window is open.
/// </remarks>
public sealed class PhoneWindowPresenter
{
    private readonly PhoneWindowViewModel _viewModel;
    private PhoneWindow? _window;
    private Task? _load;

    public PhoneWindowPresenter(PhoneWindowViewModel viewModel)
    {
        _viewModel = Guard.NotNull(viewModel);
    }

    public PhoneWindowViewModel ViewModel => _viewModel;

    public bool IsOpen => _window is not null;

    internal PhoneWindow? Window => _window;

    /// <summary>Loads the saved settings once; every caller shares the one load.</summary>
    public Task EnsureLoadedAsync() => _load ??= _viewModel.LoadAsync();

    /// <summary>The global shortcut: show the window and, when nothing is running, ask the last-used phone.</summary>
    public async Task ShowFromHotkeyAsync()
    {
        await EnsureLoadedAsync();
        ShowOrFocus();
        _viewModel.RequestLastUsedPhoneIfIdle();
    }

    /// <summary>Opens the window, or brings the open one forward.</summary>
    public void ShowOrFocus()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_window is { } open)
        {
            if (open.WindowState == WindowState.Minimized)
                open.WindowState = WindowState.Normal;

            open.Activate();
            return;
        }

        var load = EnsureLoadedAsync();
        if (load.IsCompleted)
            Open();
        else
            OpenAfterLoadAsync(load).FireAndForget("PhoneWindow.Open");
    }

    /// <summary>Closes the window; its own close handler stops the session.</summary>
    public void Close()
    {
        Dispatcher.UIThread.VerifyAccess();
        _window?.Close();
    }

    private async Task OpenAfterLoadAsync(Task load)
    {
        await load;
        if (_window is null)
            Open();
    }

    private void Open()
    {
        var window = new PhoneWindow(_viewModel);
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_window, window))
                _window = null;
        };
        _window = window;
        window.ShowPlaced();
    }
}
