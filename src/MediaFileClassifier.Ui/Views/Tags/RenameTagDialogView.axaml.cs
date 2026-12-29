using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MediaFileClassifier.Ui.Views.Tags;

/// <summary>
/// The view of <see cref="ViewModels.Tags.RenameTagDialogViewModel"/>. Focus starts in the name, with its text selected.
/// </summary>
public sealed partial class RenameTagDialogView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RenameTagDialogView"/> class.
    /// </summary>
    public RenameTagDialogView() => InitializeComponent();

    /// <inheritdoc />
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        Dispatcher.UIThread.Post(FocusFirst, DispatcherPriority.Loaded);
    }

    private void FocusFirst()
    {
        if (NameBox.FindDescendantOfType<TextBox>() is { } box)
        {
            box.Focus(NavigationMethod.Tab);
            box.SelectAll();
        }
    }
}
