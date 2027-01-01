using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.Commands.Palette;

namespace MediaFileClassifier.Ui.Views.Palette;

/// <summary>
/// The command palette (E13-S09). The focus stays in the search box; closing gives it back to where it was.
/// </summary>
public partial class CommandPaletteView : UserControl
{
    private const int Page = 10;

    private readonly DispatcherTimer countTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };

    private TopLevel? window;
    private CommandPaletteViewModel? model;
    private IInputElement? lastFocus;
    private bool wasOpen;

    /// <summary>
    /// Initializes a new instance of the <see cref="CommandPaletteView"/> class.
    /// </summary>
    public CommandPaletteView()
    {
        InitializeComponent();
        Card.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        Backdrop.PointerPressed += OnBackdropPressed;
        Rows.ContainerPrepared += (_, e) => e.Container.IsHitTestVisible = model?.Rows[e.Index] is not PaletteHeading;
        Rows.PointerMoved += (_, e) => Hover(e);
        Rows.Tapped += (_, e) => Click(e);
        BackButton.Click += (_, _) => model?.Back();
        RetryButton.Click += (_, _) => model?.Retry();
        countTimer.Tick += (_, _) =>
        {
            countTimer.Stop();
            CountAnnouncer.Text = model?.CountText;
        };
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (model is not null)
        {
            model.State.PropertyChanged -= OnStateChanged;
            model.PropertyChanged -= OnModelChanged;
            model.Chosen -= OnChosen;
        }

        model = DataContext as CommandPaletteViewModel;
        if (model is not null)
        {
            model.State.PropertyChanged += OnStateChanged;
            model.PropertyChanged += OnModelChanged;
            model.Chosen += OnChosen;
        }
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        window = TopLevel.GetTopLevel(this);
        window?.AddHandler(GotFocusEvent, OnWindowGotFocus, handledEventsToo: true);
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        window?.RemoveHandler(GotFocusEvent, OnWindowGotFocus);
        window = null;
        countTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    // Where the focus was, apart from the menu: opening the palette from the View menu leaves the focus in the menu.
    private void OnWindowGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is Control control && control != SearchBox && control.FindAncestorOfType<CommandPaletteView>() is null
            && control.FindAncestorOfType<Menu>(includeSelf: true) is null && control is not MenuItem)
        {
            lastFocus = control;
        }
    }

    private void OnStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        var open = model!.State.IsOpen;
        if (open == wasOpen)
        {
            return;
        }

        wasOpen = open;
        if (open)
        {
            // Not over a flyout, such as one that asks a question.
            if ((window?.FocusManager?.GetFocusedElement() as Visual)?.FindAncestorOfType<FlyoutPresenter>() is not null)
            {
                model.State.IsOpen = false;
                return;
            }

            // After the menu has closed, and once the view is shown.
            Dispatcher.UIThread.Post(() => SearchBox.Focus(), DispatcherPriority.Background);
        }
        else
        {
            countTimer.Stop();
            CountAnnouncer.Text = null;
            if (lastFocus is Control { IsEffectivelyVisible: true } control && control.IsAttachedToVisualTree())
            {
                control.Focus();
            }
            else
            {
                window?.FocusManager?.Focus(null);
            }
        }
    }

    private void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CommandPaletteViewModel.CountText))
        {
            countTimer.Stop();
            if (model!.Query.Length > 0)
            {
                countTimer.Start();
            }
        }
        else if (e.PropertyName == nameof(CommandPaletteViewModel.Highlighted) && model!.Highlighted == 1)
        {
            // Keep the heading above the first entry in view.
            Dispatcher.UIThread.Post(() => Rows.ScrollIntoView(0), DispatcherPriority.Background);
        }
    }

    // The palette closes and the focus goes back first, so the command sees what its shortcut would (D1357).
    private void OnChosen(Action run)
    {
        model!.State.IsOpen = false;
        Dispatcher.UIThread.Post(run);
    }

    private void OnBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
        if (e.Source == Backdrop && model is not null)
        {
            model.State.IsOpen = false;
        }
    }

    private int RowAt(RoutedEventArgs e)
        => (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } item ? Rows.IndexFromContainer(item) : -1;

    private void Hover(PointerEventArgs e)
    {
        var index = RowAt(e);
        if (model is not null && index >= 0 && index < model.Rows.Count && model.Rows[index] is PaletteEntry)
        {
            // A partly visible row under the pointer must not scroll away from it.
            Rows.AutoScrollToSelectedItem = false;
            model.Highlighted = index;
            Rows.AutoScrollToSelectedItem = true;
        }
    }

    private void Click(TappedEventArgs e)
    {
        var index = RowAt(e);
        if (index >= 0)
        {
            model?.Choose(index);
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (model is null || e.KeyModifiers != KeyModifiers.None)
        {
            // Shift+Tab does nothing either.
            e.Handled |= e.Key == Key.Tab;
            return;
        }

        switch (e.Key)
        {
            case Key.Escape:
                model.Back();
                break;
            case Key.Down:
                model.Move(1);
                break;
            case Key.Up:
                model.Move(-1);
                break;
            case Key.PageDown:
                model.Move(Page, wrap: false);
                break;
            case Key.PageUp:
                model.Move(-Page, wrap: false);
                break;
            case Key.Enter when model.CanRetry:
                model.Retry();
                break;
            case Key.Enter:
                model.Choose();
                break;
            case Key.Tab or Key.F6:
                break;
            case Key.Right when SearchBox.CaretIndex >= (SearchBox.Text?.Length ?? 0)
                && model.Highlighted >= 0 && model.Rows[model.Highlighted] is PaletteEntry { HasSubmenu: true }:
                model.Choose();
                break;
            case Key.Left when model.IsSecondStep && SearchBox.CaretIndex == 0:
            case Key.Back when model.IsSecondStep && string.IsNullOrEmpty(SearchBox.Text):
                model.Back();
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
