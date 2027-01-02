using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Export;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ExportOptions;
using MediaFileClassifier.UseCases.LibraryPackages.ExportPackage;
using MediatR;

namespace MediaFileClassifier.Ui.ViewModels.Export;

/// <summary>
/// What the export dialog opens with: the scope, and the folders or items it starts on (D924).
/// </summary>
/// <param name="Scope">The scope to select.</param>
/// <param name="FolderIds">The folders to tick, for <see cref="PackageScope.Folders"/>.</param>
/// <param name="ItemIds">The items selected in the browser, whatever the scope; they make the Current selection row.</param>
public sealed record ExportPreset(
    PackageScope Scope = PackageScope.Library,
    IReadOnlyList<Id<IndexedFolder>>? FolderIds = null,
    IReadOnlyList<Id<MediaItem>>? ItemIds = null);

/// <summary>
/// Which part of the dialog shows.
/// </summary>
public enum ExportDialogState
{
    /// <summary>
    /// The options.
    /// </summary>
    Options,

    /// <summary>
    /// The export runs.
    /// </summary>
    Running,

    /// <summary>
    /// The export finished.
    /// </summary>
    Done,

    /// <summary>
    /// The export failed.
    /// </summary>
    Failed,

    /// <summary>
    /// The user cancelled the export.
    /// </summary>
    Cancelled,
}

/// <summary>
/// The export dialog (E07-S08-T02, D924 to D928): format, scope, embeddings, the size estimate, then the running,
/// done, failed and cancelled states of the one export job, which the dialog only follows.
/// </summary>
public sealed partial class ExportMetadataViewModel : ViewModelBase, IDisposable
{
    private static readonly TimeSpan CopiedFor = TimeSpan.FromSeconds(3);
    private readonly ISender sender;
    private readonly MetadataExportRunner runner;
    private readonly IFileDialogs dialogs;
    private readonly IDriveSpace space;
    private readonly ITextClipboard clipboard;
    private readonly ISettingsStore settings;
    private readonly Localizer localizer;
    private readonly TimeProvider clock;
    private ExportLibraryInfo? info;
    private IReadOnlyList<Id<MediaItem>> selection = [];
    private IReadOnlyDictionary<Id<ModelRegistration>, int> scopeRows = new Dictionary<Id<ModelRegistration>, int>();
    private int refreshes;
    private (string Drive, long FreeBytes)? freeSpace;

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportMetadataViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the queries.</param>
    /// <param name="runner">Runs the export.</param>
    /// <param name="dialogs">The Save dialog.</param>
    /// <param name="space">Free space of drives.</param>
    /// <param name="clipboard">The clipboard.</param>
    /// <param name="settings">Remembers the format.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="clock">Names the file and times "Copied".</param>
    public ExportMetadataViewModel(
        ISender sender,
        MetadataExportRunner runner,
        IFileDialogs dialogs,
        IDriveSpace space,
        ITextClipboard clipboard,
        ISettingsStore settings,
        Localizer localizer,
        TimeProvider? clock = null)
    {
        this.sender = sender;
        this.runner = runner;
        this.dialogs = dialogs;
        this.space = space;
        this.clipboard = clipboard;
        this.settings = settings;
        this.localizer = localizer;
        this.clock = clock ?? TimeProvider.System;
        FileFormat = settings.Get(MetadataExportSettings.LastFormat) switch
        {
            "csv" => ExportFormat.Csv,
            "json" => ExportFormat.Json,
            _ => ExportFormat.Package,
        };
        runner.IsDialogOpen = true;
        runner.Changed += OnRunnerChanged;
    }

    /// <summary>
    /// Raised when the dialog should close.
    /// </summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// Gets the folders to choose from.
    /// </summary>
    public IReadOnlyList<ExportFolderChoiceViewModel> Folders { get; private set; } = [];

    /// <summary>
    /// Gets or sets the format.
    /// </summary>
    [ObservableProperty]
    public partial ExportFormat FileFormat { get; set; }

    /// <summary>
    /// Gets or sets the scope.
    /// </summary>
    [ObservableProperty]
    public partial PackageScope Scope { get; set; } = PackageScope.Library;

    /// <summary>
    /// Gets or sets which embeddings go in the package.
    /// </summary>
    [ObservableProperty]
    public partial PackageEmbeddings Embeddings { get; set; } = PackageEmbeddings.ActiveModel;

    /// <summary>
    /// Gets or sets why the export couldn't start, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? StartProblem { get; set; }

    /// <summary>
    /// Gets or sets whether Copy path just copied.
    /// </summary>
    [ObservableProperty]
    public partial bool PathCopied { get; set; }

    /// <summary>Gets which part shows.</summary>
    public ExportDialogState State => runner.State switch
    {
        ExportRunState.Running => ExportDialogState.Running,
        ExportRunState.Done => ExportDialogState.Done,
        ExportRunState.Failed => ExportDialogState.Failed,
        ExportRunState.Cancelled => ExportDialogState.Cancelled,
        _ => ExportDialogState.Options,
    };

    /// <summary>Gets whether the options show.</summary>
    public bool IsOptions => State == ExportDialogState.Options;

    /// <summary>Gets whether the progress shows.</summary>
    public bool IsRunning => State == ExportDialogState.Running;

    /// <summary>Gets whether the finished message shows.</summary>
    public bool IsDone => State == ExportDialogState.Done;

    /// <summary>Gets whether the failure shows.</summary>
    public bool IsFailed => State == ExportDialogState.Failed;

    /// <summary>Gets whether the cancelled message shows.</summary>
    public bool IsCancelled => State == ExportDialogState.Cancelled;

    // Format

    /// <summary>Gets or sets whether the format is a library package.</summary>
    public bool IsPackage
    {
        get => FileFormat == ExportFormat.Package;
        set => ChooseFormat(value, ExportFormat.Package);
    }

    /// <summary>Gets or sets whether the format is a spreadsheet.</summary>
    public bool IsCsv
    {
        get => FileFormat == ExportFormat.Csv;
        set => ChooseFormat(value, ExportFormat.Csv);
    }

    /// <summary>Gets or sets whether the format is JSON.</summary>
    public bool IsJson
    {
        get => FileFormat == ExportFormat.Json;
        set => ChooseFormat(value, ExportFormat.Json);
    }

    /// <summary>Gets whether the format is a flat file.</summary>
    public bool IsFlat => FileFormat != ExportFormat.Package;

    /// <summary>Gets the note under the format radios for a flat file.</summary>
    public string FlatNote => FileFormat == ExportFormat.Csv ? localizer.Get("Export_Csv_Note") : localizer.Get("Export_Json_Note");

    // Scope

    /// <summary>Gets or sets whether the whole library is the scope.</summary>
    public bool IsScopeLibrary
    {
        get => Scope == PackageScope.Library;
        set => ChooseScope(value, PackageScope.Library);
    }

    /// <summary>Gets or sets whether chosen folders are the scope.</summary>
    public bool IsScopeFolders
    {
        get => Scope == PackageScope.Folders;
        set => ChooseScope(value, PackageScope.Folders);
    }

    /// <summary>Gets or sets whether the current selection is the scope.</summary>
    public bool IsScopeSelection
    {
        get => Scope == PackageScope.Selection;
        set => ChooseScope(value, PackageScope.Selection);
    }

    /// <summary>Gets whether the Current selection row shows.</summary>
    public bool HasSelection => selection.Count > 0;

    /// <summary>Gets the number of items in the library, as text.</summary>
    public string LibraryDetail => Items(localizer, info?.ItemCount ?? 0);

    /// <summary>Gets the selection's number of items, as text.</summary>
    public string SelectionDetail => Items(localizer, selection.Count);

    /// <summary>Gets the folders row's detail text.</summary>
    public string FoldersDetail
    {
        get
        {
            var chosen = Folders.Where(folder => folder.IsChosen).ToList();
            // With none ticked, why the export can't start says so below.
            return chosen.Count == 0
                ? string.Empty
                : localizer.Format(chosen.Count == 1 ? "Export_Folders_Chosen_One" : "Export_Folders_Chosen_Other", Number(chosen.Count), Number(chosen.Sum(folder => folder.ItemCount)));
        }
    }

    /// <summary>Gets the accessible name of the library row.</summary>
    public string LibraryAccessibleName => localizer.Format("Export_Scope_Library_Name", LibraryDetail);

    /// <summary>Gets the accessible name of the folders row.</summary>
    public string FoldersAccessibleName => localizer.Format("Export_Scope_Folders_Name", Folders.Count(folder => folder.IsChosen));

    /// <summary>Gets the accessible name of the selection row.</summary>
    public string SelectionAccessibleName => localizer.Format("Export_Scope_Selection_Name", SelectionDetail);

    /// <summary>Gets the number of items the export holds.</summary>
    public int ScopeItemCount => Scope switch
    {
        PackageScope.Folders => Folders.Where(folder => folder.IsChosen).Sum(folder => folder.ItemCount),
        PackageScope.Selection => selection.Count,
        _ => info?.ItemCount ?? 0,
    };

    /// <summary>Gets the note about offline files, or <see langword="null"/>.</summary>
    public string? OfflineNote
    {
        get
        {
            var offline = Scope switch
            {
                PackageScope.Folders => Folders.Where(folder => folder.IsChosen && folder.IsOffline).Sum(folder => folder.ItemCount),
                PackageScope.Selection => 0,
                _ => info?.OfflineItemCount ?? 0,
            };
            return offline > 0 ? localizer.Format("Export_Offline", Number(offline)) : null;
        }
    }

    /// <summary>Gets the note about what a partial export includes, or <see langword="null"/>.</summary>
    public string? PartialNote => Scope == PackageScope.Library || IsFlat ? null : localizer.Get("Export_Partial_Note");

    /// <summary>Gets whether the library has no items.</summary>
    public bool IsEmptyLibrary => info is { ItemCount: 0 };

    // Include

    /// <summary>Gets whether the collections row shows.</summary>
    public bool ShowCollections => !IsFlat && info is { } library && (library.CollectionCount > 0 || library.SavedSearchCount > 0);

    /// <summary>Gets whether the library has embeddings.</summary>
    public bool HasEmbeddings => info is { Models.Count: > 0 };

    /// <summary>Gets whether the embedding radios show.</summary>
    public bool ShowEmbeddingChoices => !IsFlat && HasEmbeddings;

    /// <summary>Gets whether the "No embeddings yet" line shows.</summary>
    public bool ShowNoEmbeddings => !IsFlat && info is not null && !HasEmbeddings;

    /// <summary>Gets whether the Include group shows at all.</summary>
    public bool ShowInclude => ShowCollections || ShowEmbeddingChoices || ShowNoEmbeddings;

    /// <summary>Gets whether the All models row shows: it's hidden when only one model has embeddings (D925).</summary>
    public bool ShowAllModels => info is { Models.Count: >= 2 };

    /// <summary>Gets or sets whether no embeddings go in.</summary>
    public bool IsEmbeddingsNone
    {
        get => Embeddings == PackageEmbeddings.None;
        set => ChooseEmbeddings(value, PackageEmbeddings.None);
    }

    /// <summary>Gets or sets whether the active model's embeddings go in.</summary>
    public bool IsEmbeddingsActive
    {
        get => Embeddings == PackageEmbeddings.ActiveModel;
        set => ChooseEmbeddings(value, PackageEmbeddings.ActiveModel);
    }

    /// <summary>Gets or sets whether every model's embeddings go in.</summary>
    public bool IsEmbeddingsAll
    {
        get => Embeddings == PackageEmbeddings.AllModels;
        set => ChooseEmbeddings(value, PackageEmbeddings.AllModels);
    }

    /// <summary>Gets the bytes of the active model's embeddings in this scope.</summary>
    public long ActiveBytes => ModelsInScope().Where(model => model.IsActive).Sum(Bytes);

    /// <summary>Gets the bytes of every model's embeddings in this scope.</summary>
    public long AllBytes => ModelsInScope().Sum(Bytes);

    /// <summary>Gets the "saves about" text of the None row.</summary>
    public string NoneDetail => localizer.Format("Export_Embeddings_Saves", Size(ActiveBytes));

    /// <summary>Gets the active model's name and size.</summary>
    public string ActiveDetail => $"{ActiveName}  ≈ {Size(ActiveBytes)}";

    /// <summary>Gets the All models row's size.</summary>
    public string AllDetail => $"≈ {Size(AllBytes)}";

    /// <summary>Gets the All models row's label.</summary>
    public string AllLabel => localizer.Format("Export_Embeddings_All", Number(info?.Models.Count ?? 0));

    /// <summary>Gets the accessible name of the None row.</summary>
    public string NoneAccessibleName => localizer.Get("Export_Embeddings_None_Name");

    /// <summary>Gets the accessible name of the Active row.</summary>
    public string ActiveAccessibleName => localizer.Format("Export_Embeddings_Active_Name", ActiveName, Size(ActiveBytes));

    /// <summary>Gets the accessible name of the All row.</summary>
    public string AllAccessibleName => localizer.Format("Export_Embeddings_All_Name", Size(AllBytes));

    // Size and destination

    /// <summary>Gets the estimated bytes of the export.</summary>
    public long EstimatedBytes => ExportSizeEstimate.Total(FileFormat, ScopeItemCount, IncludedEmbeddingBytes);

    /// <summary>Gets the size line.</summary>
    public string SizeText => localizer.Format(IsFlat ? "Export_Size_File" : "Export_Size", Size(EstimatedBytes));

    /// <summary>Gets the line about the room the file needs, or <see langword="null"/>.</summary>
    public string? FreeText => freeSpace is { } free && !NoSpace
        ? localizer.Format("Export_Free", Size(EstimatedBytes), free.Drive)
        : null;

    /// <summary>Gets whether the drive lacks room.</summary>
    public bool NoSpace => freeSpace is { } free && free.FreeBytes < EstimatedBytes;

    /// <summary>Gets the sentence for a drive that lacks room, or <see langword="null"/>.</summary>
    public string? NoSpaceText => freeSpace is { } free && NoSpace
        ? localizer.Format("Export_NoSpace", free.Drive, Size(EstimatedBytes), Localization.Format.FileSize(free.FreeBytes))
        : null;

    /// <summary>Gets the accessible name of the size line.</summary>
    public string SizeAccessibleName => freeSpace is { } free
        ? localizer.Format("Export_Size_Name", Size(EstimatedBytes), free.Drive)
        : SizeText;

    /// <summary>Gets the suggested file name.</summary>
    public string SuggestedName
    {
        get
        {
            var name = string.Concat((info?.LibraryName ?? "Library").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c));
            return $"{name}-metadata-{clock.GetLocalNow():yyyy-MM-dd}{Extension(FileFormat)}";
        }
    }

    /// <summary>Gets whether Export… can be pressed.</summary>
    public bool CanExport => IsOptions && info is not null && ScopeItemCount > 0 && !NoSpace;

    /// <summary>Gets the sentence that explains why Export… is off, or <see langword="null"/>.</summary>
    public string? WhyCannotExport
    {
        get
        {
            if (info is null || !IsOptions)
            {
                return null;
            }

            if (IsEmptyLibrary)
            {
                return localizer.Get("Export_Empty");
            }

            return Scope == PackageScope.Folders && Folders.All(folder => !folder.IsChosen) ? localizer.Get("Export_Folders_None") : null;
        }
    }

    // Running, done, failed

    /// <summary>Gets the running title.</summary>
    public string RunningTitle => localizer.Plural("Export_Running", runner.Run?.ItemCount ?? 0, Number(runner.Run?.ItemCount ?? 0));

    /// <summary>Gets where the export writes.</summary>
    public string DestinationPath => runner.Run?.DestinationPath ?? string.Empty;

    /// <summary>Gets whether the bar has no known length.</summary>
    public bool IsIndeterminate => runner.ItemCount == 0 || runner.ItemsWritten >= runner.ItemCount || runner.ItemsWritten == 0;

    /// <summary>Gets the bar's value, 0 to 100.</summary>
    public double Percent => runner.ItemCount == 0 ? 0 : 100.0 * runner.ItemsWritten / runner.ItemCount;

    /// <summary>Gets the percent, as text.</summary>
    public string PercentText => IsIndeterminate ? string.Empty : localizer.Format("Export_Percent", Number((long)Percent));

    /// <summary>Gets the stage, as text.</summary>
    public string StageText => runner.ItemsWritten == 0 ? localizer.Get("Export_Stage_Prepare")
        : runner.ItemsWritten >= runner.ItemCount ? localizer.Get("Export_Stage_Finish")
        : localizer.Get("Export_Stage_Items");

    /// <summary>Gets the written and total items, as text.</summary>
    public string CountText => localizer.Format("Export_Count", Number(runner.ItemsWritten), Number(runner.ItemCount));

    /// <summary>Gets the time left, as text, or <see langword="null"/>.</summary>
    public string? TimeLeftText => runner.TimeLeft is { } left ? localizer.Format("Export_TimeLeft", new ProgressText(localizer).TimeLeft(left)) : null;

    /// <summary>Gets the accessible name of the progress bar.</summary>
    public string ProgressAccessibleName => IsIndeterminate ? localizer.Get("Export_Stage_Finish") : localizer.Format("Export_Progress_Name", Number((long)Percent));

    /// <summary>Gets the finished summary: items and size.</summary>
    public string DoneSummary => runner.Result is { } result ? localizer.Plural("Export_Done_Summary", result.ItemCount, Number(result.ItemCount), Localization.Format.FileSize(result.SizeBytes)) : string.Empty;

    /// <summary>Gets what the file holds, or <see langword="null"/> for a flat file.</summary>
    public string? DoneIncluded
    {
        get
        {
            if (runner.Result is not { } result || runner.Run is not { Format: ExportFormat.Package } run)
            {
                return null;
            }

            if (result.EmbeddingModels.Count == 0)
            {
                return localizer.Get("Export_Done_NoEmbeddings");
            }

            var names = result.EmbeddingModels.Select(id => info?.Models.FirstOrDefault(model => model.Id == id)?.Name ?? id.ToString()!);
            var parts = new List<string> { localizer.Format("Export_Done_Embeddings", string.Join(", ", names)) };

            // A partial export holds only the collections of its items, which the dialog can't count.
            if (run.Options.Scope == PackageScope.Library && info is { } library)
            {
                if (library.CollectionCount > 0)
                {
                    parts.Add(localizer.Format(library.CollectionCount == 1 ? "Export_Done_Collections_One" : "Export_Done_Collections_Other", Number(library.CollectionCount)));
                }

                if (library.SavedSearchCount > 0)
                {
                    parts.Add(localizer.Format(library.SavedSearchCount == 1 ? "Export_Done_Searches_One" : "Export_Done_Searches_Other", Number(library.SavedSearchCount)));
                }
            }

            return localizer.Format("Export_Done_Included", string.Join(" · ", parts));
        }
    }

    /// <summary>Gets the failure sentence.</summary>
    public string FailureText => localizer.Get(ExportFailures.Key(runner.Failure ?? ExportFailure.Other));

    /// <summary>Gets whether Choose another place shows.</summary>
    public bool CanChooseOtherPlace => runner.Failure is { } failure && ExportFailures.OffersAnotherPlace(failure);

    /// <summary>
    /// Loads the options and applies what the dialog opened for.
    /// </summary>
    /// <param name="preset">The scope and its folders or items.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the options show.</returns>
    public async Task InitializeAsync(ExportPreset preset, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preset);

        info = await sender.Send(new GetExportOptionsQuery(), cancellationToken);
        selection = preset.ItemIds ?? [];
        var ticked = preset.FolderIds?.ToHashSet() ?? [];
        Folders =
        [
            .. (info?.Folders ?? []).Select(folder => new ExportFolderChoiceViewModel(folder, ticked.Contains(folder.Id), localizer)),
        ];
        foreach (var folder in Folders)
        {
            folder.PropertyChanged += OnFolderChanged;
        }

        Scope = preset.Scope switch
        {
            PackageScope.Selection when selection.Count == 0 => PackageScope.Library,
            PackageScope.Folders when Folders.All(folder => !folder.IsChosen) => PackageScope.Library,
            var scope => scope,
        };
        freeSpace = space.Get(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        OnPropertyChanged(string.Empty);
        await RefreshRowsAsync(cancellationToken);
    }

    /// <summary>
    /// Tells the dialog its window closed: a finished export has been seen then, and a running one goes on.
    /// </summary>
    public void WindowClosed()
    {
        runner.IsDialogOpen = false;
        runner.Acknowledge();
        Dispose();
    }

    /// <inheritdoc />
    public void Dispose() => runner.Changed -= OnRunnerChanged;

    internal static string Items(Localizer localizer, int count) =>
        localizer.Format(count == 1 ? "Export_Items_One" : "Export_Items_Other", Number(count));

    private static string Number(long value) => Localization.Format.Number(value);

    private static string Extension(ExportFormat format) => format switch
    {
        ExportFormat.Csv => ".csv",
        ExportFormat.Json => ".json",
        _ => ".mfcpkg",
    };

    private string Size(long bytes) => Localization.Format.FileSize(ExportSizeEstimate.Round(bytes));

    private string ActiveName => (ModelsInScope().FirstOrDefault(model => model.IsActive) ?? info?.Models.FirstOrDefault(model => model.IsActive))?.Name ?? string.Empty;

    private long Bytes(ExportModelInfo model) => scopeRows.TryGetValue(model.Id, out var rows)
        ? ExportSizeEstimate.Embeddings(new EmbeddingModelRows(model.Id, rows, model.Dimension))
        : 0;

    private IEnumerable<ExportModelInfo> ModelsInScope() => (info?.Models ?? []).Where(model => scopeRows.ContainsKey(model.Id));

    private long IncludedEmbeddingBytes => IsFlat ? 0 : Embeddings switch
    {
        PackageEmbeddings.None => 0,
        PackageEmbeddings.ActiveModel => ActiveBytes,
        _ => AllBytes,
    };

    private void ChooseFormat(bool value, ExportFormat format)
    {
        if (value)
        {
            FileFormat = format;
        }
    }

    private void ChooseScope(bool value, PackageScope scope)
    {
        if (value)
        {
            Scope = scope;
        }
    }

    private void ChooseEmbeddings(bool value, PackageEmbeddings embeddings)
    {
        if (value)
        {
            Embeddings = embeddings;
        }
    }

    partial void OnFileFormatChanged(ExportFormat value)
    {
        settings.SetValue(MetadataExportSettings.LastFormat, value switch
        {
            ExportFormat.Csv => "csv",
            ExportFormat.Json => "json",
            _ => "package",
        });
        StartProblem = null;
        OnPropertyChanged(string.Empty);
    }

    partial void OnScopeChanged(PackageScope value)
    {
        StartProblem = null;
        OnPropertyChanged(string.Empty);
        _ = RefreshRowsAsync(CancellationToken.None);
    }

    partial void OnEmbeddingsChanged(PackageEmbeddings value) => OnPropertyChanged(string.Empty);

    private void OnFolderChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ExportFolderChoiceViewModel.IsChosen))
        {
            OnPropertyChanged(string.Empty);
            if (Scope == PackageScope.Folders)
            {
                _ = RefreshRowsAsync(CancellationToken.None);
            }
        }
    }

    private async Task RefreshRowsAsync(CancellationToken cancellationToken)
    {
        // The newest question wins: a slow answer to an older scope is dropped.
        var mine = ++refreshes;
        var query = Scope switch
        {
            PackageScope.Folders => new GetExportEmbeddingsQuery(PackageScope.Folders, [.. Folders.Where(folder => folder.IsChosen).Select(folder => folder.Id)]),
            PackageScope.Selection => new GetExportEmbeddingsQuery(PackageScope.Selection, null, selection),
            _ => new GetExportEmbeddingsQuery(PackageScope.Library),
        };
        IReadOnlyList<EmbeddingModelRows> rows;
        try
        {
            rows = await sender.Send(query, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            rows = [];
        }

        if (mine != refreshes)
        {
            return;
        }

        scopeRows = rows.ToDictionary(row => row.ModelId, row => row.Rows);
        OnPropertyChanged(string.Empty);
    }

    private void OnRunnerChanged(object? sender, EventArgs e) => OnPropertyChanged(string.Empty);

    private ExportRun BuildRun(string path)
    {
        var embeddings = IsFlat ? PackageEmbeddings.None : Embeddings;
        var options = Scope switch
        {
            PackageScope.Folders => new LibraryPackageOptions(PackageScope.Folders, embeddings, [.. Folders.Where(folder => folder.IsChosen).Select(folder => folder.Id)]),
            PackageScope.Selection => new LibraryPackageOptions(PackageScope.Selection, embeddings, ItemIds: selection),
            _ => new LibraryPackageOptions(PackageScope.Library, embeddings),
        };
        return new ExportRun(FileFormat, options, path, ScopeItemCount);
    }

    private FileTypeFilter FileType() => FileFormat switch
    {
        ExportFormat.Csv => new FileTypeFilter(localizer.Get("Export_FileType_Csv"), ["*.csv"]),
        ExportFormat.Json => new FileTypeFilter(localizer.Get("Export_FileType_Json"), ["*.json"]),
        _ => new FileTypeFilter(localizer.Get("Export_FileType_Package"), ["*.mfcpkg"]),
    };

    [RelayCommand]
    private async Task ExportAsync()
    {
        if (!CanExport)
        {
            return;
        }

        StartProblem = null;
        string? path;
        try
        {
            path = await dialogs.PickSaveFileAsync(new SaveFileRequest(localizer.Get("Export_Title"), SuggestedName, [FileType()]));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StartProblem = localizer.Get("Export_Failed_Other");
            return;
        }

        // Cancelling the Save dialog leaves the options as they were.
        if (path is null)
        {
            return;
        }

        // The writer builds its temporary file beside the destination, so that drive needs the room (section 2.4).
        // A shortage there is told, but doesn't disable Export…, so the user can pick another place.
        if (space.Get(path) is { } chosen && chosen.FreeBytes < EstimatedBytes)
        {
            StartProblem = localizer.Format("Export_NoSpace", chosen.Drive, Size(EstimatedBytes), Localization.Format.FileSize(chosen.FreeBytes));
            OnPropertyChanged(string.Empty);
            return;
        }

        await StartAsync(BuildRun(path));
    }

    private async Task StartAsync(ExportRun run)
    {
        var outcome = await runner.StartAsync(run);
        StartProblem = outcome switch
        {
            ExportPackageOutcome.Started => null,
            ExportPackageOutcome.Busy => localizer.Get("Export_AlreadyRunning"),
            ExportPackageOutcome.DestinationFolderMissing => localizer.Get("Export_Failed_Gone"),
            ExportPackageOutcome.NothingChosen => localizer.Get("Export_Folders_None"),
            _ => localizer.Get("Command_NoLibraryOpen"),
        };
        OnPropertyChanged(string.Empty);
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private Task CancelExportAsync() => runner.CancelAsync();

    [RelayCommand]
    private async Task CopyPathAsync()
    {
        await clipboard.SetTextAsync(DestinationPath);
        PathCopied = true;
        try
        {
            await Task.Delay(CopiedFor, clock);
        }
        finally
        {
            PathCopied = false;
        }
    }

    [RelayCommand]
    private Task ShowInFolderAsync() => runner.RevealAsync();

    [RelayCommand]
    private Task CopyDetailsAsync() =>
        clipboard.SetTextAsync(localizer.Format("Export_Details", FailureText, runner.FailureDetail ?? string.Empty, DestinationPath));

    [RelayCommand]
    private async Task TryAgainAsync()
    {
        if (runner.Run is not { } run)
        {
            return;
        }

        runner.Acknowledge();
        await StartAsync(run);
    }

    [RelayCommand]
    private async Task ChooseAnotherPlaceAsync()
    {
        runner.Acknowledge();
        await ExportAsync();
    }

    [RelayCommand]
    private void SelectAllFolders()
    {
        foreach (var folder in Folders)
        {
            folder.IsChosen = true;
        }
    }

    [RelayCommand]
    private void ClearFolders()
    {
        foreach (var folder in Folders)
        {
            folder.IsChosen = false;
        }
    }
}
