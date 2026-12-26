using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using MediaFileClassifier.Ui.ViewModels.Backups;

namespace MediaFileClassifier.Ui.Views.Backups;

/// <summary>
/// The Restore window's content.
/// </summary>
public sealed partial class RestoreLibraryView : UserControl
{
    private RestoreLibraryViewModel? followed;

    /// <summary>
    /// Initializes a new instance of the <see cref="RestoreLibraryView"/> class.
    /// </summary>
    public RestoreLibraryView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        followed = DataContext as RestoreLibraryViewModel;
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
        if (e.PropertyName == nameof(RestoreLibraryViewModel.State))
        {
            FocusStartControl();
        }
    }

    // On the list the chosen backup; before a restore Cancel, so that restoring needs a deliberate press.
    private void FocusStartControl() => Dispatcher.UIThread.Post(
        () =>
        {
            Control? target = followed?.State switch
            {
                RestoreDialogState.List when followed.Selected is { } row => BackupList.ContainerFromItem(row) ?? BackupList,
                RestoreDialogState.List => ChooseFileButton,
                RestoreDialogState.Checking => CancelCheckButton,
                RestoreDialogState.Confirm => ConfirmCancelButton,
                RestoreDialogState.ConfirmUndo => UndoCancelButton,
                RestoreDialogState.Failed => FailedCloseButton,
                _ => null,
            };
            target?.Focus();
        },
        DispatcherPriority.Loaded);
}
