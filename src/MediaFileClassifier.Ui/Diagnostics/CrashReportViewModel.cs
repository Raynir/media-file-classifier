using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.UseCases.Diagnostics;

namespace MediaFileClassifier.Ui.Diagnostics;

/// <summary>
/// The "didn't close properly" card and its report viewer (E19-S08-T01, D852): shown once after a run that ended
/// without a clean exit, on the shared overlay card. View report is the default, so the user reads the text before
/// copying it; the viewer shows exactly the text that Copy and Save… use.
/// </summary>
public sealed partial class CrashReportViewModel : ViewModelBase, IDisposable
{
    /// <summary>
    /// The page for a new issue in the repository. Nothing of the report goes into the address: the user pastes it.
    /// </summary>
    public static readonly Uri NewIssueAddress = new(About.AboutViewModel.RepositoryUrl + "/issues/new");

    /// <summary>
    /// How long the Copy button says "Copied".
    /// </summary>
    public static readonly TimeSpan CopiedDuration = TimeSpan.FromSeconds(3);

    private readonly Localizer localizer;
    private readonly ITextClipboard clipboard;
    private readonly ITextFileSaver saver;
    private readonly ILinkLauncher links;
    private readonly IFolderLauncher? folders;
    private readonly UiTimer copiedTimer;
    private string? savedFolder;
    private string suggestedFileName = "crash-report.txt";

    /// <summary>
    /// Initializes a new instance of the <see cref="CrashReportViewModel"/> class.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="clipboard">The clipboard.</param>
    /// <param name="saver">The save dialog.</param>
    /// <param name="links">Opens the new-issue page.</param>
    /// <param name="clock">Times the "Copied" state.</param>
    /// <param name="folders">Opens the folder of a saved report, or <see langword="null"/> where that isn't offered.</param>
    public CrashReportViewModel(Localizer localizer, ITextClipboard clipboard, ITextFileSaver saver, ILinkLauncher links, TimeProvider clock, IFolderLauncher? folders = null)
    {
        this.localizer = localizer;
        this.clipboard = clipboard;
        this.saver = saver;
        this.links = links;
        this.folders = folders;
        copiedTimer = new UiTimer(clock, CopiedDuration);
        copiedTimer.Tick += (_, _) =>
        {
            copiedTimer.Stop();
            IsCopied = false;
        };
    }

    /// <summary>Gets a value indicating whether the card is shown.</summary>
    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    /// <summary>Gets a value indicating whether the report viewer is shown in place of the card's text.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSummary))]
    public partial bool IsViewing { get; private set; }

    /// <summary>Gets a value indicating whether the card's text and buttons are shown, not the viewer.</summary>
    public bool IsSummary => !IsViewing;

    /// <summary>Gets the last-run line, e.g. "Last run: 11/12/2026 14:02 · version 1.6.0".</summary>
    [ObservableProperty]
    public partial string LastRunText { get; private set; } = string.Empty;

    /// <summary>Gets the redacted report, exactly as it is copied and saved.</summary>
    [ObservableProperty]
    public partial string ReportText { get; private set; } = string.Empty;

    /// <summary>Gets a value indicating whether the report has any log lines; without them Copy and Save… are off.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyCommand), nameof(SaveCommand))]
    public partial bool HasLog { get; private set; }

    /// <summary>Gets a value indicating whether the Copy button says "Copied", for three seconds after a copy.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CopyLabel), nameof(CopyName))]
    public partial bool IsCopied { get; private set; }

    /// <summary>Gets the Copy button's text.</summary>
    public string CopyLabel => localizer.Get(IsCopied ? "Crash_Copied" : "Crash_Copy");

    /// <summary>Gets the Copy button's accessible name.</summary>
    public string CopyName => localizer.Get(IsCopied ? "Crash_CopiedName" : "Crash_CopyName");

    /// <summary>Gets the caption under the buttons: copied, saved or the save error; empty for none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCaption))]
    public partial string Caption { get; private set; } = string.Empty;

    /// <summary>Gets a value indicating whether there is a caption.</summary>
    public bool HasCaption => Caption.Length > 0;

    /// <summary>Gets a value indicating whether the caption reports an error.</summary>
    [ObservableProperty]
    public partial bool IsCaptionError { get; private set; }

    /// <summary>Gets a value indicating whether the caption offers to open the folder of the saved report.</summary>
    [ObservableProperty]
    public partial bool CanOpenSavedFolder { get; private set; }

    /// <summary>
    /// Shows the card for a report.
    /// </summary>
    /// <param name="report">The report of the newest run that didn't close properly.</param>
    public void Show(CrashReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        // "1.6.0 (a1b2c3d)" reads as version 1.6.0 on the card; the report itself has the commit.
        var version = report.Version.Split(" (", 2)[0];
        LastRunText = localizer.Format("Crash_LastRun", Format.DateTime(report.StartedAt), version);
        ReportText = report.Report.Text;
        HasLog = report.Report.HasLog;
        suggestedFileName = report.FilePath is { } file ? Path.GetFileName(file) : suggestedFileName;
        IsViewing = false;
        ClearCaption();
        IsOpen = true;
    }

    /// <inheritdoc />
    public void Dispose() => copiedTimer.Dispose();

    [RelayCommand]
    private void View() => IsViewing = true;

    [RelayCommand]
    private void Back() => IsViewing = false;

    [RelayCommand]
    private void Dismiss()
    {
        IsOpen = false;
        IsViewing = false;
        copiedTimer.Stop();
        IsCopied = false;
    }

    [RelayCommand(CanExecute = nameof(HasLog))]
    private async Task CopyAsync()
    {
        try
        {
            await clipboard.SetTextAsync(ReportText);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Another app holding the clipboard: the card says so instead of showing nothing.
            SetCaption(localizer.Get("Crash_CopyFailed"), isError: true, folder: null);
            return;
        }

        IsCopied = true;
        SetCaption(localizer.Get("Crash_CopiedNote"), isError: false, folder: null);
        copiedTimer.Stop();
        copiedTimer.Start();
    }

    [RelayCommand(CanExecute = nameof(HasLog))]
    private async Task SaveAsync()
    {
        try
        {
            if (await saver.SaveAsync(localizer.Get("Crash_SaveTitle"), suggestedFileName, localizer.Get("Crash_SaveFileType"), ReportText) is { } saved)
            {
                // The folder is the user's choice, so only the file name is shown.
                SetCaption(localizer.Format("Crash_Saved", saved.FileName), isError: false, folder: saved.Folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetCaption(localizer.Format("Crash_SaveFailed", ex.Message), isError: true, folder: null);
        }
    }

    [RelayCommand]
    private async Task OpenSavedFolderAsync()
    {
        if (savedFolder is not null && folders is not null)
        {
            await folders.OpenFolderAsync(savedFolder);
        }
    }

    [RelayCommand]
    private async Task ReportOnGitHubAsync()
    {
        if (!await links.OpenAsync(NewIssueAddress))
        {
            SetCaption(localizer.Format("Crash_LinkFailed", NewIssueAddress), isError: true, folder: null);
        }
    }

    private void SetCaption(string text, bool isError, string? folder)
    {
        Caption = text;
        IsCaptionError = isError;
        savedFolder = folder;
        CanOpenSavedFolder = folder is not null && folders is not null;
    }

    private void ClearCaption() => SetCaption(string.Empty, isError: false, folder: null);
}
