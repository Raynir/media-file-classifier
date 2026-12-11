using Avalonia.Controls;
using Avalonia.Threading;
using MediaFileClassifier.Ui.ViewModels.Settings;

namespace MediaFileClassifier.Ui.Views.Settings;

/// <summary>
/// The recent searches' switch and "Clear history…" inside the Settings "Search" page. A question asked in place takes
/// the keyboard focus on Cancel (E09-S08, design section 4).
/// </summary>
public partial class SearchSettingsSectionView : UserControl
{
    private SearchSettingsSectionViewModel? viewModel;

    /// <summary>
    /// Initializes a new instance of the <see cref="SearchSettingsSectionView"/> class.
    /// </summary>
    public SearchSettingsSectionView()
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

        viewModel = DataContext as SearchSettingsSectionViewModel;
        if (viewModel is not null)
        {
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SearchSettingsSectionViewModel.IsAskingDisable) && viewModel is { IsAskingDisable: true })
        {
            Dispatcher.UIThread.Post(() => CancelDisableButton.Focus());
        }
        else if (e.PropertyName == nameof(SearchSettingsSectionViewModel.IsAskingClear) && viewModel is { IsAskingClear: true })
        {
            Dispatcher.UIThread.Post(() => CancelClearButton.Focus());
        }
    }
}
