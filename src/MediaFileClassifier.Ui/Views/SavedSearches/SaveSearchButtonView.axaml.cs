using Avalonia.Controls;
using Avalonia.Threading;
using MediaFileClassifier.Ui.SavedSearches;

namespace MediaFileClassifier.Ui.Views.SavedSearches;

/// <summary>
/// Shows a <see cref="SaveSearchButtonViewModel"/>. The popover is set up as it opens, closes when the view model asks,
/// and gives the focus back to the star when it closes.
/// </summary>
public partial class SaveSearchButtonView : UserControl
{
    private SaveSearchButtonViewModel? viewModel;

    /// <summary>
    /// Initializes a new instance of the <see cref="SaveSearchButtonView"/> class.
    /// </summary>
    public SaveSearchButtonView()
    {
        InitializeComponent();
        var flyout = (Flyout)StarButton.Flyout!;
        flyout.Opening += async (_, _) =>
        {
            if (viewModel is not null)
            {
                await viewModel.PrepareAsync();
            }
        };
        flyout.Closed += (_, _) => StarButton.Focus();
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (viewModel is not null)
        {
            viewModel.CloseRequested -= OnCloseRequested;
        }

        viewModel = DataContext as SaveSearchButtonViewModel;
        if (viewModel is not null)
        {
            viewModel.CloseRequested += OnCloseRequested;
        }
    }

    private void OnCloseRequested(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => StarButton.Flyout?.Hide());
}
