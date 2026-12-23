using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using MediaFileClassifier.Ui.ViewModels.Export;

namespace MediaFileClassifier.Ui.Views.Export;

/// <summary>
/// Shows an <see cref="ExportMetadataViewModel"/>.
/// </summary>
public partial class ExportMetadataView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ExportMetadataView"/> class.
    /// </summary>
    public ExportMetadataView()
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
        if (DataContext is ExportMetadataViewModel viewModel)
        {
            var shown = viewModel.State;
            viewModel.PropertyChanged += (_, _) =>
            {
                if (viewModel.State != shown)
                {
                    shown = viewModel.State;
                    Dispatcher.UIThread.Post(FocusStartControl);
                }
            };
        }
    }

    // Focus starts on the chosen format (section 7); the progress, done and failed states focus their main button.
    private void FocusStartControl()
    {
        if (DataContext is not ExportMetadataViewModel viewModel)
        {
            return;
        }

        Control? target = viewModel.State switch
        {
            ExportDialogState.Running => RunInBackgroundButton,
            ExportDialogState.Done => ShowInFolderButton,
            ExportDialogState.Failed => TryAgainButton,
            ExportDialogState.Cancelled => CancelledCloseButton,
            _ => viewModel.IsCsv ? CsvRadio : viewModel.IsJson ? JsonRadio : PackageRadio,
        };
        target.Focus();
    }
}
