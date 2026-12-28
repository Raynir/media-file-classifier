using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.ViewModels.Settings;

namespace MediaFileClassifier.Ui.Views.Settings;

/// <summary>
/// Settings › Library › Edit history (E07-S07). A question takes the keyboard focus on Cancel, and Esc cancels it.
/// </summary>
public partial class LibraryHistorySectionView : UserControl
{
    private LibraryHistorySectionViewModel? viewModel;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryHistorySectionView"/> class.
    /// </summary>
    public LibraryHistorySectionView()
    {
        InitializeComponent();
        Prompt.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && viewModel is not null)
            {
                viewModel.CancelDeleteCommand.Execute(null);
                RetentionBox.Focus();
                e.Handled = true;
            }
        };
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Follow(DataContext as LibraryHistorySectionViewModel);
    }

    /// <inheritdoc />
    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Follow(DataContext as LibraryHistorySectionViewModel);
        if (viewModel is not null)
        {
            var section = viewModel;
            await SectionLifetime.AttachAsync(section);
            Reveal();
        }
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        viewModel?.Detach();

        // The view model lives as long as the app, so the view mustn't stay subscribed to it.
        Follow(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void Follow(LibraryHistorySectionViewModel? next)
    {
        if (viewModel is not null)
        {
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        viewModel = next;
        if (viewModel is not null)
        {
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void Reveal()
    {
        if (viewModel is not { IsRevealWanted: true } wanted || !this.IsAttachedToVisualTree())
        {
            return;
        }

        // After the sections above have been laid out, or they push this one out of view again.
        Dispatcher.UIThread.Post(
            () =>
            {
                wanted.IsRevealWanted = false;
                this.BringIntoView();
                RetentionBox.Focus(NavigationMethod.Tab);
            },
            DispatcherPriority.ApplicationIdle);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LibraryHistorySectionViewModel.IsRevealWanted))
        {
            Reveal();
        }

        if (e.PropertyName == nameof(LibraryHistorySectionViewModel.IsAsking) && viewModel is { IsAsking: true })
        {
            Dispatcher.UIThread.Post(() => CancelDeleteButton.Focus(NavigationMethod.Tab));
        }
    }
}
