using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using MediaFileClassifier.Ui.ViewModels.Backups;

namespace MediaFileClassifier.Ui.Views.Backups;

/// <summary>
/// The Restore as a new library window's content.
/// </summary>
public sealed partial class RestoreAsNewLibraryView : UserControl
{
    private RestoreAsNewLibraryViewModel? followed;

    /// <summary>
    /// Initializes a new instance of the <see cref="RestoreAsNewLibraryView"/> class.
    /// </summary>
    public RestoreAsNewLibraryView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        followed = DataContext as RestoreAsNewLibraryViewModel;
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
        if (e.PropertyName == nameof(RestoreAsNewLibraryViewModel.State))
        {
            FocusStartControl();
        }
    }

    // On the form the name (design section 7).
    private void FocusStartControl() => Dispatcher.UIThread.Post(
        () =>
        {
            switch (followed?.State)
            {
                case RestoreAsNewState.Form:
                    FieldsView.FocusName();
                    break;
                case RestoreAsNewState.Checking:
                    CancelCheckButton.Focus();
                    break;
                case RestoreAsNewState.Problem:
                    ProblemCloseButton.Focus();
                    break;
                case RestoreAsNewState.AlreadyHere:
                    AlreadyCancelButton.Focus();
                    break;
                case RestoreAsNewState.Failed:
                    FailedCloseButton.Focus();
                    break;
            }
        },
        DispatcherPriority.Loaded);
}
