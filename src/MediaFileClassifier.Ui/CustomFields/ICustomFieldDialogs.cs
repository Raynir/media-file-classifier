using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.CustomFields;
using MediaFileClassifier.Ui.Views.CustomFields;

namespace MediaFileClassifier.Ui.CustomFields;

/// <summary>
/// The questions the custom fields dialog asks on top of itself.
/// </summary>
public interface ICustomFieldDialogs
{
    /// <summary>
    /// Asks a question about a deletion.
    /// </summary>
    /// <param name="question">The question.</param>
    /// <returns>Whether it was confirmed.</returns>
    Task<bool> ConfirmAsync(CustomFieldQuestionViewModel question);

    /// <summary>
    /// Asks what to do with unsaved changes of a field.
    /// </summary>
    /// <param name="fieldName">The field's name.</param>
    /// <returns>The answer.</returns>
    Task<UnsavedChangesChoice> AskUnsavedAsync(string fieldName);
}

/// <summary>
/// Shows the questions over the custom fields window.
/// </summary>
public sealed class CustomFieldDialogs(Localizer localizer) : ICustomFieldDialogs
{
    /// <inheritdoc />
    public Task<bool> ConfirmAsync(CustomFieldQuestionViewModel question)
    {
        ArgumentNullException.ThrowIfNull(question);

        if (Owner() is not { } owner)
        {
            return Task.FromResult(false);
        }

        var window = Dialog(question.Title, question);
        question.Answered += (_, confirmed) => window.Close(confirmed);
        return window.ShowDialog<bool>(owner);
    }

    /// <inheritdoc />
    public async Task<UnsavedChangesChoice> AskUnsavedAsync(string fieldName)
    {
        if (Owner() is not { } owner)
        {
            return UnsavedChangesChoice.Stay;
        }

        var prompt = new UnsavedChangesViewModel(fieldName, localizer);
        var window = Dialog(prompt.Title, prompt);
        prompt.Answered += (_, choice) => window.Close(choice);
        return await window.ShowDialog<UnsavedChangesChoice>(owner);
    }

    private static Window Dialog(string title, object content) => new()
    {
        Title = title,
        Content = content,
        SizeToContent = SizeToContent.WidthAndHeight,
        CanResize = false,
        ShowInTaskbar = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
    };

    private static Window? Owner() =>
        Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.Windows.OfType<CustomFieldsWindow>().LastOrDefault() ?? desktop.MainWindow
            : null;
}
