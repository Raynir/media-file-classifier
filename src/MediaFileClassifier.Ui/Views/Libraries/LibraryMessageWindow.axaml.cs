using Avalonia.Controls;
using Avalonia.Interactivity;
using MediaFileClassifier.Ui.Analysis;

namespace MediaFileClassifier.Ui.Views.Libraries;

/// <summary>
/// A modal question with two answers. <c>ShowDialog&lt;bool&gt;</c> returns <c>true</c> for the primary answer.
/// </summary>
public partial class LibraryMessageWindow : Window
{
    private LongVideoPrompt? longVideos;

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
    /// Makes the primary answer the safe one of a question about leaving: it goes last (D1473), keeps the accent
    /// fill and the focus, and Escape gives it too.
    /// </summary>
    /// <returns>This window.</returns>
    public LibraryMessageWindow WithSafeAnswerLast()
    {
        var buttons = (Panel)PrimaryButton.Parent!;
        buttons.Children.Remove(PrimaryButton);
        buttons.Children.Add(PrimaryButton);
        SecondaryButton.IsCancel = false;
        PrimaryButton.IsCancel = true;
        return this;
    }

    /// <summary>
    /// Gets a value indicating whether the user chose to read fewer frames of the long videos.
    /// </summary>
    public bool IsReduceChecked => ReduceCheck.IsChecked == true;

    /// <summary>
    /// Shows the long videos of an analysis and the choice to read fewer frames of them, which changes the message.
    /// The focus starts on the primary button.
    /// </summary>
    /// <param name="prompt">The words.</param>
    /// <returns>This window.</returns>
    public LibraryMessageWindow WithLongVideos(LongVideoPrompt prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        longVideos = prompt;
        LongVideosText.Text = prompt.Warning;
        LongVideosList.ItemsSource = prompt.Videos;
        ReduceCheck.Content = prompt.ReduceLabel;
        LongVideosPanel.IsVisible = true;
        Opened += (_, _) => PrimaryButton.Focus();
        return this;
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

    private void OnReduceChanged(object? sender, RoutedEventArgs e)
    {
        if (longVideos is { } prompt)
        {
            MessageText.Text = IsReduceChecked ? prompt.ReducedMessage : prompt.Message;
        }
    }

    private void OnPrimary(object? sender, RoutedEventArgs e) => Close(true);

    private void OnSecondary(object? sender, RoutedEventArgs e) => Close(false);
}
