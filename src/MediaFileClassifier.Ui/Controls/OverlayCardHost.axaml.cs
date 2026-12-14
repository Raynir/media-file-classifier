using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;

namespace MediaFileClassifier.Ui.Controls;

/// <summary>
/// The overlay card the About, update and crash screens share: a dimmed scrim over the window and a centered card of
/// <c>Size.Dialog.Width</c> holding the content. Put the host over the window and show or hide it with
/// its own <see cref="Visual.IsVisible"/>. Showing it moves the focus to the card, Tab cycles
/// inside it, Esc and a click on the scrim run <see cref="CloseCommand"/>, and hiding it gives the focus back to what
/// had it before. The content brings its own header and buttons.
/// </summary>
public partial class OverlayCardHost : ContentControl
{
    /// <summary>Defines the <see cref="CloseCommand"/> property.</summary>
    public static readonly StyledProperty<ICommand?> CloseCommandProperty =
        AvaloniaProperty.Register<OverlayCardHost, ICommand?>(nameof(CloseCommand));

    /// <summary>Defines the <see cref="Title"/> property.</summary>
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<OverlayCardHost, string?>(nameof(Title));

    private IInputElement? focusBeforeOpening;
    private Border? scrim;
    private Border? card;

    /// <summary>
    /// Initializes a new instance of the <see cref="OverlayCardHost"/> class.
    /// </summary>
    public OverlayCardHost()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Gets or sets the command that closes the card; Esc and a click on the scrim run it.
    /// </summary>
    public ICommand? CloseCommand
    {
        get => GetValue(CloseCommandProperty);
        set => SetValue(CloseCommandProperty, value);
    }

    /// <summary>
    /// Gets or sets the accessible name of the card.
    /// </summary>
    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <inheritdoc />
    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        scrim?.RemoveHandler(PointerPressedEvent, OnScrimPressed);
        scrim = e.NameScope.Find<Border>("PART_Scrim");
        card = e.NameScope.Find<Border>("PART_Card");
        scrim?.AddHandler(PointerPressedEvent, OnScrimPressed);
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsVisibleProperty)
        {
            return;
        }

        if (IsVisible)
        {
            focusBeforeOpening = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            Dispatcher.UIThread.Post(
                () =>
                {
                    // Closed again before the focus moved: it must not take the focus back.
                    if (IsVisible)
                    {
                        card?.Focus();
                    }
                },
                DispatcherPriority.Input);
        }
        else
        {
            focusBeforeOpening?.Focus();
            focusBeforeOpening = null;
        }
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape)
        {
            e.Handled = Close();
        }
    }

    private void OnScrimPressed(object? sender, PointerPressedEventArgs e) => Close();

    private bool Close()
    {
        if (CloseCommand is { } command && command.CanExecute(null))
        {
            command.Execute(null);
            return true;
        }

        return false;
    }
}
