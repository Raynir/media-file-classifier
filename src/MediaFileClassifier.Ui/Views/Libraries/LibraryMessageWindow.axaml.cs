using Avalonia.Controls;
using Avalonia.Interactivity;

namespace MediaFileClassifier.Ui.Views.Libraries;

/// <summary>
/// A modal question with two answers. <c>ShowDialog&lt;bool&gt;</c> returns <c>true</c> for the primary answer.
/// </summary>
public partial class LibraryMessageWindow : Window
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryMessageWindow"/> class. Used by the XAML designer only.
    /// </summary>
    public LibraryMessageWindow()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryMessageWindow"/> class.
    /// </summary>
    /// <param name="message">The question.</param>
    /// <param name="primary">The primary answer, e.g. "Restore".</param>
    /// <param name="secondary">The other answer, e.g. "Keep as is", or <c>null</c> for a notice with one button.</param>
    public LibraryMessageWindow(string message, string primary, string? secondary)
        : this()
    {
        MessageText.Text = message;
        PrimaryButton.Content = primary;
        SecondaryButton.Content = secondary;
        if (secondary is null)
        {
            SecondaryButton.IsVisible = false;
            PrimaryButton.IsCancel = true;
        }
    }

    /// <summary>
    /// Gets a value indicating whether the optional choice is ticked.
    /// </summary>
    public bool IsOptionChecked => OptionCheck.IsChecked == true;

    /// <summary>
    /// Adds a choice that goes with the answer, unticked.
    /// </summary>
    /// <param name="label">The check box's text.</param>
    /// <param name="help">The line under it.</param>
    /// <returns>This window.</returns>
    public LibraryMessageWindow WithOption(string label, string help)
    {
        OptionCheck.Content = label;
        OptionHelp.Text = help;
        OptionPanel.IsVisible = true;
        Avalonia.Automation.AutomationProperties.SetHelpText(OptionCheck, help);
        return this;
    }

    /// <summary>
    /// Shows the link to where FFmpeg can be downloaded under the message (MFC-1170).
    /// </summary>
    /// <returns>This window.</returns>
    public LibraryMessageWindow WithFfmpegLink()
    {
        FfmpegLink.IsVisible = true;
        return this;
    }

    private void OnPrimary(object? sender, RoutedEventArgs e) => Close(true);

    private void OnSecondary(object? sender, RoutedEventArgs e) => Close(false);
}
