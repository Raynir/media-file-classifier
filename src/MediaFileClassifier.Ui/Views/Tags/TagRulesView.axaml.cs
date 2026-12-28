using Avalonia.Controls;
using Avalonia.Input;

namespace MediaFileClassifier.Ui.Views.Tags;

/// <summary>
/// The view of <see cref="ViewModels.Tags.TagRulesViewModel"/>.
/// </summary>
public sealed partial class TagRulesView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TagRulesView"/> class.
    /// </summary>
    public TagRulesView() => InitializeComponent();

    /// <summary>
    /// Gives the focus to "Find a rule", with its text selected.
    /// </summary>
    public void FocusFind()
    {
        FindRuleBox.Focus(NavigationMethod.Tab);
        FindRuleBox.SelectAll();
    }
}
