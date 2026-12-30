using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Shell;

namespace MediaFileClassifier.Ui.ViewModels;

/// <summary>
/// The answer to the question whether to keep working in the background.
/// </summary>
public enum CloseAnswer
{
    /// <summary>The window stays. Also what closing the question another way means.</summary>
    Cancel,

    /// <summary>The app quits.</summary>
    Quit,

    /// <summary>The window hides and the app goes on.</summary>
    KeepRunning,
}

/// <summary>
/// Asks whether to keep running, quit or stay when the app closes while work remains (D1340).
/// </summary>
public sealed partial class CloseQuestionViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CloseQuestionViewModel"/> class.
    /// </summary>
    /// <param name="state">What the app is doing.</param>
    /// <param name="localizer">UI strings.</param>
    public CloseQuestionViewModel(CloseState state, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(localizer);

        var lines = new List<string>();
        if (state.IsBackupRunning)
        {
            lines.Add(localizer["CloseQuestion_Backup"]);
        }

        if (state.IsRestoreRunning)
        {
            lines.Add(localizer["CloseQuestion_Restore"]);
        }

        if (state.IsUndoRunning)
        {
            lines.Add(localizer["CloseQuestion_Undo"]);
        }

        if (state.PendingItems == 1)
        {
            lines.Add(localizer[state.IsPaused ? "CloseQuestion_PausedOne" : "CloseQuestion_ProcessingOne"]);
        }
        else if (state.PendingItems > 1)
        {
            lines.Add(localizer.Format(state.IsPaused ? "CloseQuestion_Paused" : "CloseQuestion_Processing", Format.Number(state.PendingItems)));
        }

        Message = string.Join(Environment.NewLine, lines);
        CanKeepRunning = state.CanHide;
        QuitHelp = localizer[(state.IsBackupRunning, state.PendingItems > 0, state.IsRestoreRunning || state.IsUndoRunning) switch
        {
            (true, true, _) => "CloseQuestion_QuitHelpBackupItems",
            (true, false, _) => "CloseQuestion_QuitHelpBackup",
            (false, _, true) => "CloseQuestion_QuitHelpWaits",
            _ => "CloseQuestion_QuitHelp",
        }];
    }

    /// <summary>
    /// Raised with the user's answer.
    /// </summary>
    public event EventHandler<CloseAnswer>? Answered;

    /// <summary>
    /// Gets what is still going on.
    /// </summary>
    public string Message { get; }

    /// <summary>
    /// Gets what Quit does.
    /// </summary>
    public string QuitHelp { get; }

    /// <summary>
    /// Gets a value indicating whether the app can go on without its window.
    /// </summary>
    public bool CanKeepRunning { get; }

    /// <summary>
    /// Gets or sets a value indicating whether the answer becomes the setting. Cancel changes nothing.
    /// </summary>
    [ObservableProperty]
    public partial bool RememberChoice { get; set; }

    [RelayCommand]
    private void KeepRunning() => Answered?.Invoke(this, CloseAnswer.KeepRunning);

    [RelayCommand]
    private void Quit() => Answered?.Invoke(this, CloseAnswer.Quit);

    [RelayCommand]
    private void Cancel() => Answered?.Invoke(this, CloseAnswer.Cancel);
}
