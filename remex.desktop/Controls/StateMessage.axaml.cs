using System.Windows.Input;
using Avalonia;
using Avalonia.Controls.Primitives;

namespace Remex.Desktop.Controls;

/// <summary>
/// The one empty / error presentation for every view (RemEx-a17sh.5): a title, an optional hint and,
/// only where the view already has a retry or refresh command, one button. Loading stays with
/// <see cref="BusyPlaceholder"/>.
/// </summary>
/// <remarks>
/// Wording: empty is "No &lt;things&gt; yet" plus what to do next; error is "Couldn't load
/// &lt;things&gt;" plus what to do next. <see cref="IsError"/> colours the title so a failure never
/// reads as an empty list. <see cref="IsCompact"/> is for a card or a sub-list.
/// </remarks>
public partial class StateMessage : TemplatedControl
{
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<StateMessage, string?>(nameof(Title));

    public static readonly StyledProperty<string?> HintProperty =
        AvaloniaProperty.Register<StateMessage, string?>(nameof(Hint));

    public static readonly StyledProperty<string?> ActionTextProperty =
        AvaloniaProperty.Register<StateMessage, string?>(nameof(ActionText));

    public static readonly StyledProperty<ICommand?> ActionCommandProperty =
        AvaloniaProperty.Register<StateMessage, ICommand?>(nameof(ActionCommand));

    public static readonly StyledProperty<bool> IsErrorProperty =
        AvaloniaProperty.Register<StateMessage, bool>(nameof(IsError));

    public static readonly StyledProperty<bool> IsCompactProperty =
        AvaloniaProperty.Register<StateMessage, bool>(nameof(IsCompact));

    public static readonly StyledProperty<bool> IsPrimaryActionProperty =
        AvaloniaProperty.Register<StateMessage, bool>(nameof(IsPrimaryAction));

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Hint
    {
        get => GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }

    public string? ActionText
    {
        get => GetValue(ActionTextProperty);
        set => SetValue(ActionTextProperty, value);
    }

    public ICommand? ActionCommand
    {
        get => GetValue(ActionCommandProperty);
        set => SetValue(ActionCommandProperty, value);
    }

    public bool IsError
    {
        get => GetValue(IsErrorProperty);
        set => SetValue(IsErrorProperty, value);
    }

    public bool IsCompact
    {
        get => GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    /// <summary>A filled button, for an empty state whose one next step is the page's main action.</summary>
    public bool IsPrimaryAction
    {
        get => GetValue(IsPrimaryActionProperty);
        set => SetValue(IsPrimaryActionProperty, value);
    }

    public StateMessage()
    {
        InitializeComponent();
        UpdateVisualState();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == HintProperty ||
            change.Property == ActionTextProperty ||
            change.Property == ActionCommandProperty ||
            change.Property == IsErrorProperty ||
            change.Property == IsCompactProperty ||
            change.Property == IsPrimaryActionProperty)
        {
            UpdateVisualState();
        }
    }

    private void UpdateVisualState()
    {
        Classes.Set("error", IsError);
        Classes.Set("compact", IsCompact);
        Classes.Set("has-hint", !string.IsNullOrWhiteSpace(Hint));
        Classes.Set("has-action", ActionCommand is not null && !string.IsNullOrWhiteSpace(ActionText));
        Classes.Set("primary-action", IsPrimaryAction);
    }
}
