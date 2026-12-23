using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace MediaFileClassifier.Ui.Views.Import;

/// <summary>
/// The keys of a report list (E07-S09 section 9): the list is one tab stop, and Left and Right move between a row and
/// its buttons.
/// </summary>
internal static class ReportRowKeys
{
    public static void Attach(ListBox list) => list.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);

    /// <summary>Gets the row that a key pressed on it or on one of its buttons belongs to.</summary>
    /// <param name="source">The key event's source.</param>
    /// <returns>The row, or <see langword="null"/>.</returns>
    public static ListBoxItem? RowOf(object? source) => (source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);

    private static void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right) || RowOf(e.Source) is not { } row)
        {
            return;
        }

        var buttons = row.GetVisualDescendants().OfType<Button>()
            .Where(button => button is { Focusable: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true })
            .ToList();
        var index = e.Source is Button focused ? buttons.IndexOf(focused) : -1;
        var next = index + (e.Key == Key.Right ? 1 : -1);
        if (next < -1 || next >= buttons.Count)
        {
            e.Handled = true;
            return;
        }

        Control target = next < 0 ? row : buttons[next];
        e.Handled = target.Focus(NavigationMethod.Directional);
    }
}
