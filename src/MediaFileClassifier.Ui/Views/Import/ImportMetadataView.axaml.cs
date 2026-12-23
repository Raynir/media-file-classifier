using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using MediaFileClassifier.Ui.ViewModels.Import;

namespace MediaFileClassifier.Ui.Views.Import;

/// <summary>
/// The content of the import dialog.
/// </summary>
public partial class ImportMetadataView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ImportMetadataView"/> class.
    /// </summary>
    public ImportMetadataView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // After the window has placed its own focus.
        Dispatcher.UIThread.Post(FocusStartControl, DispatcherPriority.Background);
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is ImportMetadataViewModel viewModel)
        {
            var shown = viewModel.State;
            viewModel.PropertyChanged += (_, _) =>
            {
                if (viewModel.State != shown)
                {
                    shown = viewModel.State;
                    Dispatcher.UIThread.Post(FocusStartControl, DispatcherPriority.Background);
                }
            };
        }
    }

    // Focus starts on each step's main button (design section 9); on Cancel while checking.
    private void FocusStartControl()
    {
        if (DataContext is not ImportMetadataViewModel viewModel)
        {
            return;
        }

        Control target = viewModel.State switch
        {
            ImportDialogState.Summary => viewModel.CanStart ? StartButton : SummaryCancelButton,
            ImportDialogState.Refused => viewModel.CanCheckForUpdates ? CheckUpdatesButton
                : viewModel.CanRetryCheck ? RetryCheckButton
                : viewModel.CanChooseOther ? ChooseOtherButton : RefusedCloseButton,
            ImportDialogState.Importing => RunInBackgroundButton,
            ImportDialogState.Done => viewModel.CanOpenReport ? OpenReportButton : DoneCloseButton,
            ImportDialogState.Failed => viewModel.CanRetryImport ? RetryImportButton : FailedCloseButton,
            ImportDialogState.Cancelled => CancelledCloseButton,
            _ => CheckingCancelButton,
        };
        target.Focus();
    }
}
