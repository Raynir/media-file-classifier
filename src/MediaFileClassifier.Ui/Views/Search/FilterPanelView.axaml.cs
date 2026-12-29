using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Data.Converters;
using Avalonia.Threading;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Search.Filters;

namespace MediaFileClassifier.Ui.Views.Search;

/// <summary>
/// The filter controls in the Filters flyout (E10-S02-T01).
/// </summary>
public partial class FilterPanelView : UserControl
{
    private FacetCountsLoader? counting;
    private bool shown;

    /// <summary>
    /// Initializes a new instance of the <see cref="FilterPanelView"/> class.
    /// </summary>
    public FilterPanelView()
    {
        InitializeComponent();
        AddHandler(LostFocusEvent, OnLostFocus, RoutingStrategies.Bubble);
        AddHandler(KeyDownEvent, OnKeys, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// Gets a converter from an included tag to the accessible name of its remove button.
    /// </summary>
    public static IValueConverter RemoveIncludedName { get; } = new FuncValueConverter<string?, string>(tag => Localizer.Current.Format("Filter_TagRemoveIncluded", tag));

    /// <summary>
    /// Gets a converter from an excluded tag to the accessible name of its remove button.
    /// </summary>
    public static IValueConverter RemoveExcludedName { get; } = new FuncValueConverter<string?, string>(tag => Localizer.Current.Format("Filter_TagRemoveExcluded", tag));

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        shown = true;
        CountWhileShown();
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        shown = false;
        CountWhileShown();
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        CountWhileShown();
    }

    // Counts are fetched only while the flyout shows the panel (D1200). The data context can come after the panel does.
    private void CountWhileShown()
    {
        var wanted = shown ? (DataContext as FilterBarViewModel)?.Counts : null;
        if (!ReferenceEquals(wanted, counting))
        {
            counting?.SetOpen(false);
            counting = wanted;
            counting?.SetOpen(true);
        }
    }

    // A drop-down that closes in the flyout leaves the focus in the window behind it, so Tab would go on there.
    private void OnDropDownClosed(object? sender, EventArgs e)
    {
        if (sender is ComboBox box)
        {
            Dispatcher.UIThread.Post(() =>
            {
                // A click on another control of the panel keeps its focus, and one outside has closed the flyout.
                if (shown && !IsKeyboardFocusWithin && box.IsEffectivelyVisible)
                {
                    box.Focus(NavigationMethod.Tab);
                }
            });
        }
    }

    private static void OnLostFocus(object? sender, RoutedEventArgs e)
    {
        if (e.Source is TextBox { DataContext: FilterEditorViewModel editor })
        {
            editor.Normalize();
        }
    }

    // Left and Right close and open a group, and move a switch at once; the switch is one Tab stop.
    private static void OnKeys(object? sender, KeyEventArgs e)
    {
        var delta = e.Key switch { Key.Left => -1, Key.Right => 1, _ => 0 };
        if (delta == 0 || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        if (e.Source is ToggleButton { DataContext: FilterGroupViewModel group } header && header.Classes.Contains("FilterGroup"))
        {
            group.IsExpanded = delta > 0;
            e.Handled = true;
        }
        else if (e.Source is RadioButton { DataContext: YesNoFilterViewModel choice, Parent: Panel segments } radio && radio.Classes.Contains("Segment"))
        {
            choice.Move(delta);
            segments.Children.OfType<RadioButton>().FirstOrDefault(part => part.IsChecked == true)?.Focus(NavigationMethod.Directional);
            e.Handled = true;
        }
    }
}
