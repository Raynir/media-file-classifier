using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using MediaFileClassifier.Ui.ViewModels.Backups;

namespace MediaFileClassifier.Ui.Views.Backups;

/// <summary>
/// The Back up window's content.
/// </summary>
public sealed partial class BackUpLibraryView : UserControl
{
    private BackUpLibraryViewModel? followed;
    private Control? focused;

    /// <summary>
    /// Initializes a new instance of the <see cref="BackUpLibraryView"/> class.
    /// </summary>
    public BackUpLibraryView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        followed = DataContext as BackUpLibraryViewModel;
        if (followed is not null)
        {
            followed.PropertyChanged += OnViewModelChanged;
        }

        FocusStartControl();
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (followed is not null)
        {
            followed.PropertyChanged -= OnViewModelChanged;
            followed = null;
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BackUpLibraryViewModel.IsOptions) or nameof(BackUpLibraryViewModel.IsRunning)
            or nameof(BackUpLibraryViewModel.IsDone) or nameof(BackUpLibraryViewModel.IsFailed))
        {
            FocusStartControl();
        }
        else if (e.PropertyName == nameof(BackUpLibraryViewModel.IsWeeklyOn) && followed is { IsWeeklyOn: true })
        {
            // The pressed button is gone, so the focus goes back to where the done state starts.
            Dispatcher.UIThread.Post(() => ShowInFolderButton.Focus(), DispatcherPriority.Loaded);
        }
    }

    // Each state's button gets the focus once, not at every progress report.
    private void FocusStartControl() => Dispatcher.UIThread.Post(
        () =>
        {
            if (followed is null)
            {
                return;
            }

            Control target = followed switch
            {
                { IsRunning: true } => RunInBackgroundButton,
                { IsDone: true } => ShowInFolderButton,
                { IsFailed: true } => TryAgainButton,
                _ => BackUpButton,
            };
            if (target != focused && target.Focus())
            {
                focused = target;
            }
        },
        DispatcherPriority.Loaded);
}
