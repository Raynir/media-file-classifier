using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MediaFileClassifier.Ui.Views.Tags;

/// <summary>
/// The view of <see cref="ViewModels.Tags.MergeTagsDialogViewModel"/>. Focus starts on the kept name, or in the tag box of Merge into….
/// </summary>
public sealed partial class MergeTagsDialogView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MergeTagsDialogView"/> class.
    /// </summary>
    public MergeTagsDialogView() => InitializeComponent();

    /// <inheritdoc />
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        Dispatcher.UIThread.Post(FocusFirst, DispatcherPriority.Loaded);
    }

    private void FocusFirst()
    {
        var first = Choices.GetVisualDescendants().OfType<RadioButton>().FirstOrDefault();
        if (first is not null)
        {
            first.Focus(NavigationMethod.Tab);
        }
        else
        {
            NameBox.FindDescendantOfType<TextBox>()?.Focus(NavigationMethod.Tab);
        }
    }
}
