using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.Notifications;

namespace MediaFileClassifier.Ui.Views.Notifications;

/// <summary>
/// The notification panel: the focus and its keys (E15-S02-T02). Up and Down move between entries, Home and End
/// jump, Enter runs the entry's button, Delete removes it and Escape closes the panel.
/// </summary>
public partial class NotificationPanelView : UserControl
{
    private IInputElement? focusBeforeOpening;
    private bool keepFocus;

    /// <summary>
    /// Initializes a new instance of the <see cref="NotificationPanelView"/> class.
    /// </summary>
    public NotificationPanelView()
    {
        InitializeComponent();
        ClearAllButton.Click += (_, _) => Dispatcher.UIThread.Post(() => UndoButton.Focus(), DispatcherPriority.Input);
        UndoButton.Click += (_, _) => Dispatcher.UIThread.Post(() => FocusFirst(), DispatcherPriority.Input);
    }

    private NotificationPanelViewModel? Model => DataContext as NotificationPanelViewModel;

    /// <summary>
    /// Closes the panel after a click elsewhere, which keeps the focus where the click puts it.
    /// </summary>
    public void CloseByClick()
    {
        keepFocus = true;
        if (Model is { } model)
        {
            model.State.IsOpen = false;
        }

        keepFocus = false;
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsVisibleProperty)
        {
            return;
        }

        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (IsVisible)
        {
            focusBeforeOpening = focused;
            Dispatcher.UIThread.Post(FocusAsked, DispatcherPriority.Input);
        }
        else
        {
            // Only when the focus was here: an entry that is gone no longer has a window.
            var wasHere = focused is null or TopLevel
                || (focused is Visual visual && (TopLevel.GetTopLevel(visual) is null || this.IsVisualAncestorOf(visual)));
            if (!keepFocus && wasHere)
            {
                focusBeforeOpening?.Focus();
            }

            focusBeforeOpening = null;
        }
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || Model is not { } model)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            model.State.IsOpen = false;
            e.Handled = true;
            return;
        }

        if (RowAround(e.Source) is not { } row)
        {
            return;
        }

        var index = model.Rows.IndexOf(row);
        switch (e.Key)
        {
            case Key.Up:
                e.Handled = Focus(index - 1);
                break;
            case Key.Down:
                e.Handled = Focus(index + 1);
                break;
            case Key.Home:
                e.Handled = Focus(0);
                break;
            case Key.End:
                e.Handled = Focus(model.Rows.Count - 1);
                break;
            case Key.Delete:
                Remove(row);
                e.Handled = true;
                break;
            case Key.Enter when e.Source is Border:
                row.Actions.FirstOrDefault(action => action.RunCommand.CanExecute(null))?.RunCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private static NotificationRowViewModel? RowAround(object? source) =>
        (source as StyledElement)?.DataContext switch
        {
            NotificationRowViewModel row => row,
            NotificationRowActionViewModel => (source as Visual)?.GetVisualAncestors()
                .OfType<StyledElement>()
                .Select(element => element.DataContext)
                .OfType<NotificationRowViewModel>()
                .FirstOrDefault(),
            _ => null,
        };

    private bool Focus(int index)
    {
        if (Model is not { } model || index < 0 || index >= model.Rows.Count)
        {
            return false;
        }

        var row = model.Rows[index];
        model.SetCurrent(row);
        return this.GetVisualDescendants()
            .OfType<Border>()
            .FirstOrDefault(border => border.Classes.Contains("Entry") && border.DataContext == row)
            ?.Focus(NavigationMethod.Directional) == true;
    }

    // The entry a Windows notification was about, or the first one.
    private void FocusAsked()
    {
        var asked = Model?.State.FocusedEntry;
        var index = Model?.Rows.ToList().FindIndex(row => row.Id == asked) ?? -1;
        if (!IsVisible || index < 0 || !Focus(index))
        {
            FocusFirst();
        }
    }

    // The first entry, or the header's button while there is none.
    private void FocusFirst()
    {
        if (IsVisible && !Focus(0))
        {
            CloseButton.Focus(NavigationMethod.Directional);
        }
    }

    // The next entry takes the focus, or the previous one at the end.
    private void Remove(NotificationRowViewModel row)
    {
        if (Model is not { } model)
        {
            return;
        }

        var index = model.Rows.IndexOf(row);
        row.RemoveCommand.Execute(null);
        Dispatcher.UIThread.Post(
            () =>
            {
                if (IsVisible && !Focus(Math.Min(index, model.Rows.Count - 1)))
                {
                    UndoButton.Focus(NavigationMethod.Directional);
                }
            },
            DispatcherPriority.Input);
    }

    private void OnRemoveClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is NotificationRowViewModel row)
        {
            Remove(row);
        }
    }

    private void OnEntryGotFocus(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is NotificationRowViewModel row)
        {
            Model?.SetCurrent(row);
        }
    }
}
