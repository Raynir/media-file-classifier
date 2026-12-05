using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.Ui.Views.Details;
using MediaFileClassifier.Ui.ViewModels.Collections;

namespace MediaFileClassifier.Ui.Views.Collections;

/// <summary>
/// The Collections section of the details panel (E11-S02-T04).
/// </summary>
public partial class DetailsCollectionsView : UserControl
{
    private DetailsPanelView? panel;

    /// <summary>
    /// Initializes a new instance of the <see cref="DetailsCollectionsView"/> class.
    /// </summary>
    public DetailsCollectionsView()
    {
        // A local null, so the editor's view-model isn't inherited (the bindings would fail on it) until the panel's arrives.
        DataContext = null;
        InitializeComponent();
        var flyout = AddButton.Flyout!;
        flyout.Opened += OnFlyoutOpened;
        flyout.Closed += (_, _) => (DataContext as DetailsCollectionsViewModel)?.FlyoutClosed();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        panel = this.FindAncestorOfType<DetailsPanelView>();
        if (panel is not null)
        {
            panel.DataContextChanged += OnPanelDataContextChanged;
        }

        TakeViewModel();
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (panel is not null)
        {
            panel.DataContextChanged -= OnPanelDataContextChanged;
            panel = null;
        }
    }

    private void OnPanelDataContextChanged(object? sender, EventArgs e) => TakeViewModel();

    // The section lives inside the editors, whose view-models know nothing of collections, so it takes its own from the
    // details panel's. Binding to it would log a warning whenever the panel has no view-model yet.
    private void TakeViewModel() => DataContext = (panel?.DataContext as DetailsPanelViewModel)?.Collections;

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
