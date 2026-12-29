using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace MediaFileClassifier.Ui.Views.Details;

/// <summary>
/// The "My fields" section of the editors.
/// </summary>
public partial class CustomFieldsSectionView : UserControl
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CustomFieldsSectionView"/> class.
    /// </summary>
    public CustomFieldsSectionView()
    {
        InitializeComponent();
        AddHandler(Button.ClickEvent, OnClick);
        AddHandler(KeyDownEvent, OnChoiceKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Button button && button.Classes.Contains("ChoiceDropDown") && button.Parent is Panel row
            && row.Children.OfType<AutoCompleteBox>().FirstOrDefault() is { } box)
        {
            box.Focus();
            box.IsDropDownOpen = !box.IsDropDownOpen;
        }
    }

    // Alt+Down opens the list, as on a drop-down.
    private void OnChoiceKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.Alt
            && (e.Source as Avalonia.Visual)?.FindAncestorOfType<AutoCompleteBox>(includeSelf: true) is { } box)
        {
            box.IsDropDownOpen = true;
            e.Handled = true;
        }
    }
}
