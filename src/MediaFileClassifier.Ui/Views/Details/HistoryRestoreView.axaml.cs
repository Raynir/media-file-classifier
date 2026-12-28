using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace MediaFileClassifier.Ui.Views.Details;

/// <summary>
/// The restore popup's content (E07-S07, section 4): see <c>HistoryRestoreViewModel</c>. The focus starts on Cancel.
/// </summary>
public sealed partial class HistoryRestoreView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="HistoryRestoreView"/> class.
    /// </summary>
    public HistoryRestoreView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // After the popup's own layout, or there's nothing to focus yet.
        Dispatcher.UIThread.Post(FocusCancel, DispatcherPriority.Loaded);
    }

    internal void FocusCancel()
    {
        var (cancel, next) = CancelUnsaved.IsEffectivelyVisible ? (CancelUnsaved, Save) : (Cancel, Confirm);

        // Where nothing else can take the focus the flyout has focused Cancel already, without the focus ring, and
        // focusing it again changes nothing.
        if (cancel.IsFocused)
        {
            next.Focus();
        }

        cancel.Focus(NavigationMethod.Tab);
    }
}
