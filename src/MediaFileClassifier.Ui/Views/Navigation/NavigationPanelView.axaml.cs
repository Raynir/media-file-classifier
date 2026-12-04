using Avalonia.Controls;
using Avalonia.Input;
using MediaFileClassifier.Ui.Navigation;

namespace MediaFileClassifier.Ui.Views.Navigation;

/// <summary>
/// The navigation panel: the sections as a tree when expanded, the icon rail when collapsed. Dropping on the window imports
/// files and folders (E03-S06). An entry or a section header can have a context menu and keys (E11-S02).
/// </summary>
public partial class NavigationPanelView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="NavigationPanelView"/> class.
    /// </summary>
    public NavigationPanelView()
    {
        InitializeComponent();
    }

    private static IReadOnlyList<NavigationAction> ActionsOf(object? node) => node switch
    {
        NavigationEntry entry => entry.Actions,
        NavigationSection section => section.Actions,
        _ => [],
    };

    // The menu is built for what was clicked, so entries without actions open none.
    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if ((e.Source as Control)?.DataContext is not { } node || ActionsOf(node) is not { Count: > 0 } actions)
        {
            return;
        }

        var menu = new ContextMenu
        {
            ItemsSource = actions.Select(action => new MenuItem
            {
                Header = action.Label,
                Command = action.Command,
                InputGesture = action.Key is { } key ? new KeyGesture(key) : null,
            }).ToList(),
        };
        menu.Open((Control)e.Source);
        e.Handled = true;
    }
}
