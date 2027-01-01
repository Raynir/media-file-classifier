using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Views.Libraries;

namespace MediaFileClassifier.Ui.Analysis;

/// <summary>
/// Shows the analysis dialogs in the library message window over the main window.
/// </summary>
/// <param name="localizer">UI strings.</param>
public sealed class AnalysisDialogs(Localizer localizer) : IAnalysisDialogs
{
    /// <inheritdoc />
    public Task<bool> ConfirmAsync(string message, string confirmLabel, string cancelLabel) => ShowAsync(message, confirmLabel, cancelLabel);

    /// <inheritdoc />
    public async Task<(bool Confirmed, bool Staged)> ConfirmStageableAsync(string message, string confirmLabel, string cancelLabel)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            return (false, false);
        }

        var window = new LibraryMessageWindow(message, confirmLabel, cancelLabel)
            .WithOption(localizer.Get("Analyze_Stage"), localizer.Get("Analyze_StageHelp"));
        var confirmed = await window.ShowDialog<bool>(owner);
        return (confirmed, confirmed && window.IsOptionChecked);
    }

    /// <inheritdoc />
    public async Task<LongVideoAnswer> ConfirmLongVideosAsync(LongVideoPrompt prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            return new LongVideoAnswer(false);
        }

        var window = new LibraryMessageWindow(prompt.Message, localizer.Get("Analyze_Start"), localizer.Get("Analyze_Cancel"))
            .WithLongVideos(prompt);
        if (prompt.Stageable)
        {
            window.WithOption(localizer.Get("Analyze_Stage"), localizer.Get("Analyze_StageHelp"));
        }

        var confirmed = await window.ShowDialog<bool>(owner);
        return new LongVideoAnswer(confirmed, confirmed && window.IsOptionChecked, confirmed && window.IsReduceChecked);
    }

    /// <inheritdoc />
    public async Task ShowAsync(string message) => await ShowAsync(message, localizer.Get("Folders_Close"), null);

    private static async Task<bool> ShowAsync(string message, string primary, string? secondary)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            return false;
        }

        return await new LibraryMessageWindow(message, primary, secondary).ShowDialog<bool>(owner);
    }
}
