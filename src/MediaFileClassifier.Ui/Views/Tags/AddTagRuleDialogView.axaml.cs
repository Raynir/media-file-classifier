using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MediaFileClassifier.Ui.Views.Tags;

/// <summary>
/// The view of <see cref="ViewModels.Tags.AddTagRuleDialogViewModel"/>.
/// </summary>
public sealed partial class AddTagRuleDialogView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AddTagRuleDialogView"/> class.
    /// </summary>
    public AddTagRuleDialogView() => InitializeComponent();

    /// <inheritdoc />
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        Dispatcher.UIThread.Post(() => TagBox.FindDescendantOfType<TextBox>()?.Focus(NavigationMethod.Tab), DispatcherPriority.Loaded);
    }
}
