using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace MediaFileClassifier.Ui.Views.Tags;

/// <summary>
/// The view of <see cref="ViewModels.Tags.UndoTagDialogViewModel"/>. Focus starts on Cancel, so Enter changes nothing.
/// </summary>
public sealed partial class UndoTagDialogView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="UndoTagDialogView"/> class.
    /// </summary>
    public UndoTagDialogView() => InitializeComponent();

    /// <inheritdoc />
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        Dispatcher.UIThread.Post(FocusFirst, DispatcherPriority.Loaded);
    }

    private void FocusFirst()
    {
        CancelButton.Focus(NavigationMethod.Tab);
    }
}
