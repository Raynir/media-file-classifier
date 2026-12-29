using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace MediaFileClassifier.Ui.Views.CustomFields;

/// <summary>
/// The question before a custom field or choice is deleted. It opens on Cancel.
/// </summary>
public partial class DeleteFieldQuestionView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DeleteFieldQuestionView"/> class.
    /// </summary>
    public DeleteFieldQuestionView()
    {
        InitializeComponent();
        Loaded += (_, _) => Dispatcher.UIThread.Post(() => CancelButton.Focus(NavigationMethod.Tab), DispatcherPriority.Background);
    }
}
