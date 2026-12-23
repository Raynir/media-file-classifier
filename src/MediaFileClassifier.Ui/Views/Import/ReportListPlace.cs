using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.ViewModels.Import;

namespace MediaFileClassifier.Ui.Views.Import;

/// <summary>
/// Keeps the user's place in a report list when a load replaces its rows (MFC-1206). A row that goes takes the keyboard
/// focus with it and leaves it on nothing, and the next key press is lost. The focus goes back to the same row, or to a
/// neighbour when the row is gone, or to the selected tab when no row is left. A focus outside the list is left alone.
/// </summary>
internal sealed class ReportListPlace
{
    private readonly UserControl view;
    private readonly ItemsControl list;
    private ReportTabViewModel? tab;
    private Place? place;

    private ReportListPlace(UserControl view, ItemsControl list)
    {
        this.view = view;
        this.list = list;
        if (list is ListBox box)
        {
            // Else giving a row its selection back scrolls to it. The user's own moves bring their row into view anyway.
            box.AutoScrollToSelectedItem = false;
        }

        view.AttachedToVisualTree += (_, _) => Watch(view.DataContext as ReportTabViewModel);
        view.DetachedFromVisualTree += (_, _) => Watch(null);
        view.DataContextChanged += (_, _) => Watch(view.IsAttachedToVisualTree() ? view.DataContext as ReportTabViewModel : null);
    }

    /// <summary>Keeps the place in a tab's list from now on.</summary>
    /// <param name="view">The tab's view.</param>
    /// <param name="list">Its list.</param>
    public static void Attach(UserControl view, ItemsControl list) => _ = new ReportListPlace(view, list);

    /// <summary>Puts the focus on the selected tab soon, unless something has it by then.</summary>
    /// <param name="tabs">The tabs.</param>
    public static void FocusTabIfNothingHasIt(TabControl tabs) => Dispatcher.UIThread.Post(
        () =>
        {
            if (TopLevel.GetTopLevel(tabs) is { } top && top.FocusManager?.GetFocusedElement() is null)
            {
                (tabs.SelectedItem as TabItem)?.Focus(NavigationMethod.Tab);
            }
        },
        DispatcherPriority.Background);

    // The page lives as long as the app and the view doesn't, so the view listens only while it is shown.
    private void Watch(ReportTabViewModel? now)
    {
        if (tab == now)
        {
            return;
        }

        if (tab is not null)
        {
            tab.RowsReplacing -= OnRowsReplacing;
            tab.RowsReplaced -= OnRowsReplaced;
        }

        tab = now;
        place = null;
        if (tab is not null)
        {
            tab.RowsReplacing += OnRowsReplacing;
            tab.RowsReplaced += OnRowsReplaced;
        }
    }

    private void OnRowsReplacing(object? sender, EventArgs e)
    {
        var selected = (list as ListBox)?.SelectedIndex ?? -1;
        var focused = TopLevel.GetTopLevel(list)?.FocusManager?.GetFocusedElement() as Control;

        // Not from the realized containers: they leave out a focused row that is scrolled out of view.
        var row = focused is null || !list.IsVisualAncestorOf(focused) ? null
            : focused.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(control => list.IndexFromContainer(control) >= 0);
        if (focused is null || row is null)
        {
            place = new Place(Keys(), selected, -1, -1, 0, NavigationMethod.Unspecified, default);
            return;
        }

        var buttons = Buttons(row);
        place = new Place(
            Keys(),
            selected,
            list.IndexFromContainer(row),
            focused is Button button ? buttons.IndexOf(button) : -1,
            buttons.Count,
            focused.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Unspecified,
            row.FindAncestorOfType<ScrollViewer>()?.Offset ?? default);

        // For when no row takes the focus, also because the rows only go: the page then shows another tab.
        if (view.FindAncestorOfType<TabControl>() is { } tabs)
        {
            FocusTabIfNothingHasIt(tabs);
        }
    }

    private void OnRowsReplaced(object? sender, EventArgs e)
    {
        if (place is not { } before)
        {
            return;
        }

        place = null;
        var keys = Keys();
        var row = before.Row < 0 ? -1 : NearestOf(before.Keys, before.Row, keys);

        // The selection goes along with the focus; elsewhere it stays only on its own row.
        var selected = before.Selected < 0 ? -1
            : before.Selected == before.Row ? row
            : keys.IndexOf(before.Keys[before.Selected]);
        if (selected >= 0 && list is ListBox box)
        {
            box.SelectedIndex = selected;
        }

        if (row >= 0)
        {
            Focus(before, row, isSame: Equals(keys[row], before.Keys[before.Row]));
        }
    }

    private void Focus(Place before, int index, bool isSame)
    {
        // The new rows get their controls now: a key pressed before the next layout must not be lost.
        list.UpdateLayout();
        list.ScrollIntoView(index);
        list.UpdateLayout();
        if (list.ContainerFromIndex(index) is not { } row)
        {
            return;
        }

        var buttons = Buttons(row);

        // With another number of buttons, a conflict of the card is gone and the same place may be another field's.
        var button = isSame && before.Button >= 0 && before.ButtonCount == buttons.Count ? buttons[before.Button] : null;
        if (button?.Focus(before.Method) != true && !row.Focus(before.Method))
        {
            // A card takes no focus itself.
            _ = buttons.Any(other => other.Focus(before.Method));
        }

        // The user may have scrolled away from the row, and the focus brought it back into view.
        if (isSame && index == before.Row && row.FindAncestorOfType<ScrollViewer>() is { } scroll)
        {
            scroll.Offset = before.Offset;
        }
    }

    private List<object> Keys() => [.. list.Items.OfType<IReportRow>().Select(row => row.RowKey)];

    private static List<Button> Buttons(Control row) => [.. row.GetVisualDescendants().OfType<Button>()];

    // The row itself, else the next one still there, else the one before.
    private static int NearestOf(List<object> before, int row, List<object> now) => before.Skip(row)
        .Concat(before.Take(row).Reverse())
        .Select(key => now.IndexOf(key))
        .FirstOrDefault(index => index >= 0, -1);

    private sealed record Place(List<object> Keys, int Selected, int Row, int Button, int ButtonCount, NavigationMethod Method, Vector Offset);
}
