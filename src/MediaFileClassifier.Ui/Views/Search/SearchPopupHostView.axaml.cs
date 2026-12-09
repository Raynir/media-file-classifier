using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using MediaFileClassifier.Ui.Search.Popup;

namespace MediaFileClassifier.Ui.Views.Search;

/// <summary>
/// Draws the search popup's headers and rows (MFC-1140). It takes no keyboard focus: a click on a row activates it
/// and the search box keeps the focus. It scrolls the highlighted row into view.
/// </summary>
public partial class SearchPopupHostView : UserControl
{
    private SearchPopupViewModel? viewModel;

    /// <summary>
    /// Initializes a new instance of the <see cref="SearchPopupHostView"/> class.
    /// </summary>
    public SearchPopupHostView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (viewModel is not null)
        {
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        viewModel = DataContext as SearchPopupViewModel;
        if (viewModel is not null)
        {
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnRowPressed(object? sender, PointerPressedEventArgs e)
    {
        // Handled, so the press takes no focus from the search box.
        e.Handled = true;
        if (viewModel is not null && (sender as Control)?.DataContext is SearchPopupItem item && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            viewModel.Activate(item);
        }
    }

    private void OnRemoveClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        e.Handled = true;
        if (viewModel is not null && (sender as Control)?.DataContext is SearchPopupItem item)
        {
            viewModel.Remove(item);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SearchPopupViewModel.Highlighted) && viewModel?.Highlighted is { } item)
        {
            // After the layout, so a row that has just been added has its container.
            Dispatcher.UIThread.Post(() =>
            {
                var index = viewModel.Items.IndexOf(item);
                if (index >= 0 && List.ContainerFromIndex(index) is { } container)
                {
                    container.BringIntoView();
                }
            });
        }
    }
}
