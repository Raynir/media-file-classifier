using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace MediaFileClassifier.Ui.Views.Tags;

/// <summary>
/// The view of <see cref="ViewModels.Tags.DeleteTagsDialogViewModel"/>. Focus starts on Cancel, so Enter changes nothing.
/// </summary>
public sealed partial class DeleteTagsDialogView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DeleteTagsDialogView"/> class.
    /// </summary>
    public DeleteTagsDialogView() => InitializeComponent();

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
