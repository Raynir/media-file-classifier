using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Export;
using MediaFileClassifier.Ui.Import;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.Updates;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPreview;
using MediatR;

namespace MediaFileClassifier.Ui.ViewModels.Import;

/// <summary>
/// Which part of the import dialog shows.
/// </summary>
public enum ImportDialogState
{
    /// <summary>The package is being checked.</summary>
    Checking,

    /// <summary>The package can't be imported.</summary>
    Refused,

    /// <summary>What the import will do.</summary>
    Summary,

    /// <summary>The import runs.</summary>
    Importing,

    /// <summary>The import finished.</summary>
    Done,

    /// <summary>The import failed.</summary>
    Failed,

    /// <summary>The import was cancelled.</summary>
    Cancelled,
}

/// <summary>
/// A row of the importing step's stage list.
/// </summary>
/// <param name="Glyph">The mark: done, current or waiting.</param>
/// <param name="Name">The stage.</param>
/// <param name="Count">Items done of all, or empty.</param>
/// <param name="AccessibleName">What a screen reader says.</param>
public sealed record ImportStageRow(string Glyph, string Name, string Count, string AccessibleName);

/// <summary>
/// The import dialog (E07-S09 sections 2 to 4): checking, refused, summary, then the importing, done, failed and
/// cancelled states of the one import job, which the dialog only follows. Closing it doesn't cancel the job.
/// </summary>
/// <param name="sender">Sends the preview query.</param>
/// <param name="runner">Runs the import.</param>
/// <param name="dialogs">The Open dialog.</param>
/// <param name="space">Free space of drives.</param>
/// <param name="clipboard">The clipboard.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="commands">Runs Check for updates and Add folder, or <see langword="null"/> where there are none.</param>
public sealed partial class ImportMetadataViewModel(
    ISender sender,
    MetadataImportRunner runner,
    IFileDialogs dialogs,
    IDriveSpace space,
    ITextClipboard clipboard,
    Localizer localizer,
    Func<CommandRegistry>? commands = null) : ViewModelBase, IDisposable
{
    private CancellationTokenSource? check;
    private ImportPreview? preview;
    private LibraryPackageProblem? refusal;
    private ImportDialogState step = ImportDialogState.Checking;
    private (string Drive, long FreeBytes)? free;
    private bool subscribed;
    private bool closed;

    /// <summary>
    /// Raised when the dialog should close.
    /// </summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// Gets or sets the package the dialog is about.
    /// </summary>
    [ObservableProperty]
    public partial string PackagePath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets why the import couldn't start, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? StartProblem { get; set; }

    /// <summary>Gets which part shows.</summary>
    public ImportDialogState State => runner.State switch
    {
        ImportRunState.Running => ImportDialogState.Importing,
        ImportRunState.Done => ImportDialogState.Done,
        ImportRunState.Failed => ImportDialogState.Failed,
        ImportRunState.Cancelled => ImportDialogState.Cancelled,
        _ => step,
    };

    /// <summary>Gets whether the check shows.</summary>
    public bool IsChecking => State == ImportDialogState.Checking;

    /// <summary>Gets whether the refusal shows.</summary>
    public bool IsRefused => State == ImportDialogState.Refused;

    /// <summary>Gets whether the summary shows.</summary>
    public bool IsSummary => State == ImportDialogState.Summary;

    /// <summary>Gets whether the progress shows.</summary>
    public bool IsImporting => State == ImportDialogState.Importing;

    /// <summary>Gets whether the result shows.</summary>
    public bool IsDone => State == ImportDialogState.Done;

    /// <summary>Gets whether the failure shows.</summary>
    public bool IsFailed => State == ImportDialogState.Failed;

    /// <summary>Gets whether the cancelled message shows.</summary>
    public bool IsCancelled => State == ImportDialogState.Cancelled;

    // Header

    /// <summary>Gets the package's file name.</summary>
    public string FileName => Path.GetFileName(PackagePath);

    /// <summary>Gets the package's folder and size.</summary>
    public string FileDetail
    {
        get
        {
            try
            {
                var file = new FileInfo(PackagePath);
                return file.Exists ? $"{file.DirectoryName} · {Format.FileSize(file.Length)}" : file.DirectoryName ?? string.Empty;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return string.Empty;
            }
        }
    }

    // Refusal

    /// <summary>Gets why the package is refused.</summary>
    public string RefusalText => refusal?.Kind switch
    {
        null => string.Empty,
        LibraryPackageProblemKind.NewerFormat => localizer.Format(
            "Import_Refused_Newer", preview?.Manifest?.AppVersion ?? "?", preview?.Manifest?.FormatVersion.ToString() ?? "?", LibraryPackageFormat.CurrentVersion.Major),
        LibraryPackageProblemKind.UnsupportedOlderFormat => localizer.Format(
            "Import_Refused_Old", preview?.Manifest?.AppVersion ?? "?", preview?.Manifest?.FormatVersion.ToString() ?? "?"),
        LibraryPackageProblemKind.NotAPackage or LibraryPackageProblemKind.InvalidManifest => localizer.Get("Import_Refused_NotPackage"),
        LibraryPackageProblemKind.Unreadable => localizer.Get("Import_Refused_Unreadable"),
        LibraryPackageProblemKind.ItemCountMismatch => Damaged("Import_Damaged_Count"),
        LibraryPackageProblemKind.BrokenReference => Damaged("Import_Damaged_Links"),
        _ => Damaged("Import_Damaged_Integrity"),
    };

    /// <summary>Gets whether Check for updates shows: only for a package of a newer format.</summary>
    public bool CanCheckForUpdates => refusal?.Kind == LibraryPackageProblemKind.NewerFormat && commands is not null;

    /// <summary>Gets whether Try again shows.</summary>
    public bool CanRetryCheck => refusal?.Kind == LibraryPackageProblemKind.Unreadable;

    /// <summary>Gets whether Choose another file shows.</summary>
    public bool CanChooseOther => refusal?.Kind is not (null or LibraryPackageProblemKind.NewerFormat
        or LibraryPackageProblemKind.UnsupportedOlderFormat or LibraryPackageProblemKind.Unreadable);

    // Summary

    /// <summary>Gets where the package comes from.</summary>
    public string FromText => preview is { Summary: { } summary, Manifest: { } manifest }
        ? localizer.Format("Import_Summary_From", summary.Package.LibraryName, Format.Date(manifest.CreatedAt), PlatformName(manifest.AppPlatform), manifest.AppVersion)
        : string.Empty;

    // The manifest has "windows" or "android"; both are names.
    private static string PlatformName(string platform) =>
        platform.Length == 0 ? platform : char.ToUpperInvariant(platform[0]) + platform[1..];

    /// <summary>Gets how many items in how many folders the package has.</summary>
    public string ItemsText => Summary is { } summary
        ? localizer.Format(
            "Import_Summary_Items",
            ExportItems(summary.Package.ItemCount),
            Counted("Import_Folders", summary.Package.FolderCount))
        : string.Empty;

    /// <summary>Gets the package's collections and saved searches.</summary>
    public string LibraryDataText => Summary is { } summary
        ? $"{Counted("Export_Done_Collections", summary.Package.CollectionCount)} · {Counted("Export_Done_Searches", summary.Package.SavedSearchCount)}"
        : string.Empty;

    /// <summary>Gets the models of the package's embeddings, or <see langword="null"/>.</summary>
    public string? EmbeddingsText => Summary is { Package.EmbeddingModels.Count: > 0 } summary
        ? localizer.Format("Import_Summary_Embeddings", Names(summary.Package.EmbeddingModels))
        : null;

    /// <summary>Gets the note about models that aren't installed, or <see langword="null"/>.</summary>
    public string? ModelMissingText => Summary is { MissingModels.Count: > 0 } summary
        ? localizer.Format("Import_ModelMissing", Names(summary.MissingModels))
        : null;

    /// <summary>Gets the note about an upgraded or newer package, or <see langword="null"/>.</summary>
    public string? FormatNote => Summary switch
    {
        { WasUpgraded: true } summary => localizer.Format("Import_Note_Upgraded", summary.SourceFormat.ToString()),
        { IsNewerMinor: true } => localizer.Get("Import_Note_NewerMinor"),
        _ => null,
    };

    /// <summary>Gets whether the package came from the open library.</summary>
    public bool IsSameLibrary => Summary is { SameLibrary: true };

    /// <summary>Gets the library the import goes into.</summary>
    public string IntoText => Summary is { } summary
        ? localizer.Format("Import_Into", summary.LibraryName, ExportItems(summary.LibraryItemCount))
        : string.Empty;

    /// <summary>Gets whether the library has no items, so nothing could be matched.</summary>
    public bool IsEmptyLibrary => Summary is { LibraryItemCount: 0 };

    /// <summary>Gets what the panel under the library's name says.</summary>
    public string IntoHelp => localizer.Get(IsEmptyLibrary ? "Import_EmptyLibrary" : "Import_Into_Help");

    /// <summary>Gets whether Add folder shows.</summary>
    public bool CanAddFolder => IsEmptyLibrary && commands is not null;

    /// <summary>Gets the note about the backup.</summary>
    public string BackupText => Summary is { } summary
        ? localizer.Format("Import_Backup_Note", Format.FileSize(summary.BackupBytes), free?.Drive ?? Path.GetPathRoot(summary.BackupsDirectory) ?? string.Empty)
        : string.Empty;

    /// <summary>Gets the sentence for a drive that lacks room, or <see langword="null"/>.</summary>
    public string? NoSpaceText => Summary is { } summary && free is { } room && room.FreeBytes < summary.BackupBytes
        ? localizer.Format("Import_BackupNoSpace", room.Drive, Format.FileSize(summary.BackupBytes), Format.FileSize(room.FreeBytes))
        : null;

    /// <summary>Gets whether Start import can be pressed.</summary>
    public bool CanStart => IsSummary && Summary is not null && !IsEmptyLibrary && NoSpaceText is null;

    // Importing

    /// <summary>Gets the running title.</summary>
    public string RunningTitle => localizer.Format("Import_Running", runner.PackagePath.Length > 0 ? Path.GetFileName(runner.PackagePath) : FileName);

    /// <summary>Gets the stages, each done, current or waiting.</summary>
    public IReadOnlyList<ImportStageRow> Stages
    {
        get
        {
            var progress = runner.Progress;
            return
            [
                .. Enum.GetValues<PackageImportStage>().Select(stage =>
                {
                    var name = localizer.Get($"Import_Stage_{stage}");
                    if (progress is null || stage > progress.Stage)
                    {
                        return new ImportStageRow("○", name, string.Empty, localizer.Format("Import_Stage_Waiting", name));
                    }

                    if (stage < progress.Stage)
                    {
                        return new ImportStageRow("✓", name, string.Empty, localizer.Format("Import_Stage_Done", name));
                    }

                    var count = progress.Total > 0 ? localizer.Format("Export_Count", Format.Number(progress.Done), Format.Number(progress.Total)) : string.Empty;
                    return new ImportStageRow("▸", name, count, localizer.Format("Import_Stage_Current", name, count));
                }),
            ];
        }
    }

    /// <summary>Gets whether the bar has no known length.</summary>
    public bool IsIndeterminate => runner.Progress is not { Total: > 0 };

    /// <summary>Gets the bar's value, 0 to 100: matching is the first half, merging the second.</summary>
    public double Percent => runner.Progress switch
    {
        { Total: > 0, Stage: PackageImportStage.Matching } progress => 50.0 * progress.Done / progress.Total,
        { Total: > 0, Stage: PackageImportStage.Merging } progress => 50 + (50.0 * progress.Done / progress.Total),
        _ => 0,
    };

    /// <summary>Gets the accessible name of the progress bar.</summary>
    public string ProgressAccessibleName => localizer.Format("Import_Progress_Name", Format.Number((long)Percent));

    /// <summary>Gets whether Cancel import can be pressed: not while finishing.</summary>
    public bool CanCancelImport => IsImporting && !runner.IsCancelling && runner.Progress?.Stage != PackageImportStage.Finishing;

    // Done and failed

    /// <summary>Gets the counts of a finished import.</summary>
    public string DoneSummary => runner.Outcome?.Result is { } result
        ? localizer.Format(
            "Import_Done_Summary",
            localizer.Counted("Import_Done_Matched", result.MatchedCount),
            localizer.Counted("Report_Summary_Review", result.NeedsReviewCount))
        : string.Empty;

    /// <summary>Gets whether Open report shows.</summary>
    public bool CanOpenReport => runner.OpenReport is not null;

    /// <summary>Gets whether Open report shows for the result.</summary>
    public bool ShowOpenReport => IsDone && CanOpenReport;

    /// <summary>Gets whether Close is the result's default button.</summary>
    public bool IsDoneWithoutReport => IsDone && !CanOpenReport;

    private bool IsReportNotStored => runner.Outcome?.Failure == PackageImportFailure.ReportNotStored;

    /// <summary>Gets the failure's title.</summary>
    public string FailedTitle => localizer.Get(IsReportNotStored ? "Import_ReportNotStored_Title" : "Import_Failed_Title");

    /// <summary>Gets why it failed.</summary>
    public string FailureText => runner.Outcome?.Failure == PackageImportFailure.BackupNoSpace
        ? localizer.Format("Import_Failed_Backup_NoSpace", runner.Outcome.BackupDrive ?? string.Empty)
        : localizer.Get(runner.Outcome?.Failure switch
    {
        PackageImportFailure.BackupFailed => "Import_Failed_Backup",
        PackageImportFailure.BackupNotWritable => "Import_Failed_Backup_NotWritable",
        PackageImportFailure.PackageUnreadable => "Import_Failed_Changed",
        PackageImportFailure.ReportNotStored => "Import_ReportNotStored",
        _ => "Import_Failed_Other",
    });

    /// <summary>Gets what happened to the library.</summary>
    public string FailureLibraryText => runner.Outcome is { LibraryChanged: true } outcome
        ? localizer.Format("Import_Failed_Changed_Library", outcome.BackupPath ?? string.Empty)
        : localizer.Get("Import_Failed_Unchanged");

    /// <summary>Gets whether Try again shows: not after a failure that changed the library.</summary>
    public bool CanRetryImport => IsFailed && !IsReportNotStored && PackagePath.Length + runner.PackagePath.Length > 0;

    private ImportPreviewSummary? Summary => preview?.Summary;

    /// <summary>
    /// Checks a package, or shows the import that runs or ended.
    /// </summary>
    /// <param name="packagePath">The package, or <see langword="null"/> to show the runner's state.</param>
    /// <returns>A task that completes when the check is done.</returns>
    public async Task InitializeAsync(string? packagePath)
    {
        runner.Start();
        runner.IsDialogOpen = true;
        if (!subscribed)
        {
            subscribed = true;
            runner.Changed += OnRunnerChanged;
        }

        PackagePath = packagePath ?? runner.PackagePath;
        if (packagePath is null)
        {
            Refresh();
            return;
        }

        runner.Acknowledge();
        await CheckAsync();
    }

    /// <summary>
    /// Tells the dialog its window closed: a finished import has been seen then, and a running one goes on.
    /// </summary>
    public void WindowClosed()
    {
        if (closed)
        {
            return;
        }

        closed = true;
        runner.IsDialogOpen = false;
        runner.Acknowledge();
        Dispose();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        runner.Changed -= OnRunnerChanged;
        check?.Cancel();
        check?.Dispose();
        check = null;
    }

    private async Task CheckAsync()
    {
        check?.Cancel();
        check?.Dispose();
        var source = new CancellationTokenSource();
        check = source;
        preview = null;
        refusal = null;
        free = null;
        StartProblem = null;
        step = ImportDialogState.Checking;
        Refresh();
        ImportPreview? answer = null;
        try
        {
            answer = await sender.Send(new GetImportPreviewQuery(PackagePath), source.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            answer = new ImportPreview(Refusal: new LibraryPackageProblem(LibraryPackageProblemKind.Unreadable, ex.Message));
        }

        // A closed dialog, or a newer check, drops the answer.

        if (source.IsCancellationRequested || answer is null)
        {
            return;
        }

        preview = answer;
        refusal = answer.Refusal;
        if (answer.Summary is { } summary)
        {
            free = space.Get(summary.BackupsDirectory);
            step = ImportDialogState.Summary;
        }
        else if (refusal is not null)
        {
            step = ImportDialogState.Refused;
        }
        else
        {
            // No library is open any more: there's nothing to import into.
            CloseRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        Refresh();
    }

    private string Damaged(string reason) => localizer.Format("Import_Refused_Damaged", localizer.Get(reason));

    private string Counted(string key, int count) => localizer.Format(count == 1 ? $"{key}_One" : $"{key}_Other", Format.Number(count));

    private string ExportItems(int count) => Counted("Export_Items", count);

    private static string Names(IEnumerable<PackageEmbeddingModel> models) => string.Join(", ", models.Select(model => model.ModelName).Distinct());

    private void Refresh() => OnPropertyChanged(string.Empty);

    private void OnRunnerChanged(object? sender, EventArgs e) => Refresh();

    [RelayCommand]
    private async Task StartImportAsync()
    {
        if (!CanStart)
        {
            return;
        }

        StartProblem = null;
        ImportPackageResult result;
        try
        {
            result = await runner.StartAsync(PackagePath);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            StartProblem = localizer.Get("Import_Failed_Other");
            return;
        }

        if (result.Outcome == ImportPackageOutcome.PackageRefused)
        {
            refusal = result.Refusal;
            step = ImportDialogState.Refused;
        }
        else
        {
            StartProblem = result.Outcome switch
            {
                ImportPackageOutcome.Started => null,
                ImportPackageOutcome.Busy => localizer.Get("Import_Busy"),
                ImportPackageOutcome.EmptyLibrary => localizer.Get("Import_EmptyLibrary"),
                _ => localizer.Get("Command_NoLibraryOpen"),
            };
        }

        Refresh();
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private Task CancelImportAsync() => runner.CancelAsync();

    [RelayCommand]
    private Task TryCheckAgainAsync() => CheckAsync();

    [RelayCommand]
    private Task TryImportAgainAsync()
    {
        PackagePath = runner.PackagePath.Length > 0 ? runner.PackagePath : PackagePath;
        runner.Acknowledge();
        return CheckAsync();
    }

    [RelayCommand]
    private async Task ChooseOtherAsync()
    {
        var path = await dialogs.PickOpenFileAsync(ImportMetadataCommands.OpenRequest(localizer));
        if (path is not null)
        {
            PackagePath = path;
            await CheckAsync();
        }
    }

    [RelayCommand]
    private Task CheckForUpdatesAsync() => RunAfterClosingAsync(UpdateCommands.CheckForUpdates);

    [RelayCommand]
    private Task AddFolderAsync() => RunAfterClosingAsync(LibraryCommands.AddFolder);

    private Task RunAfterClosingAsync(string id)
    {
        AppCommand? command = null;
        commands?.Invoke().TryGet(id, out command);
        CloseRequested?.Invoke(this, EventArgs.Empty);
        return command?.ExecuteAsync() ?? Task.CompletedTask;
    }

    [RelayCommand]
    private void OpenReport()
    {
        var open = runner.OpenReport;
        CloseRequested?.Invoke(this, EventArgs.Empty);
        open?.Invoke();
    }

    [RelayCommand]
    private Task CopyDetailsAsync() =>
        clipboard.SetTextAsync(string.Join(Environment.NewLine, FailedTitle, FailureText, FailureLibraryText, runner.Outcome?.Error, runner.PackagePath));
}
