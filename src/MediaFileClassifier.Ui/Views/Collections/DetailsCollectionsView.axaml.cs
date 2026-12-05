using Avalonia.Controls;
using Avalonia.Interactivity;
using MediaFileClassifier.Ui.ViewModels.Collections;

namespace MediaFileClassifier.Ui.Views.Collections;

/// <summary>
/// The Collections section of the details panel (E11-S02-T04).
/// </summary>
public partial class DetailsCollectionsView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DetailsCollectionsView"/> class.
    /// </summary>
    public DetailsCollectionsView()
    {
        InitializeComponent();
        var flyout = AddButton.Flyout!;
        flyout.Opened += OnFlyoutOpened;
        flyout.Closed += (_, _) => (DataContext as DetailsCollectionsViewModel)?.FlyoutClosed();
    }

    private void OnFlyoutOpened(object? sender, EventArgs e)
    {
        if (DataContext is DetailsCollectionsViewModel viewModel)
        {
            _ = viewModel.LoadRowsAsync();
        }

        // The flyout's content has its own name scope, so the search box is found by type.
        ((AddButton.Flyout as Flyout)?.Content as Panel)?.Children.OfType<TextBox>().FirstOrDefault()?.Focus();
    }

    // The name dialog comes up over the section, so the flyout closes first.
    private void OnNewClick(object? sender, RoutedEventArgs e) => AddButton.Flyout?.Hide();
}
