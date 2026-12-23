using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.LibraryPackages.FlatExport;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;

namespace MediaFileClassifier.Ui.ViewModels.Import;

/// <summary>A package item that went to no file.</summary>
public sealed class UnmatchedRowViewModel : ViewModelBase, IReportRow
{
    /// <summary>Gets the package item.</summary>
    public required Guid PackageItemId { get; init; }

    /// <inheritdoc />
    public object RowKey => PackageItemId;

    /// <summary>Gets the file's name.</summary>
    public required string Name { get; init; }

    /// <summary>Gets the folder within the package: never an absolute path.</summary>
    public required string Folder { get; init; }

    /// <summary>Gets the file's size.</summary>
    public required string Size { get; init; }

    /// <summary>Gets why it went nowhere.</summary>
    public required string Reason { get; init; }

    /// <summary>Gets whether the user skipped it, so it can be reviewed again.</summary>
    public required bool IsSkipped { get; init; }

    /// <summary>Gets "{file}, {path}, {why it isn't matched}".</summary>
    public string AccessibleName => $"{Name}, {Folder}, {Reason}";
}

/// <summary>A choice of the Unmatched filter.</summary>
/// <param name="Reason">The reason, or <see langword="null"/>.</param>
/// <param name="Skipped">Whether only the skipped items show.</param>
/// <param name="Label">Its name.</param>
public sealed record UnmatchedFilter(PackageUnmatchedReason? Reason, bool Skipped, string Label)
{
    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>
/// The Unmatched tab (E07-S09 section 5.3): the items with no file in the library.
/// </summary>
public sealed partial class UnmatchedTabViewModel : ReportTabViewModel
{
    private readonly ImportReportViewModel report;
    private int filtered;

    /// <summary>Initializes a new instance of the <see cref="UnmatchedTabViewModel"/> class.</summary>
    /// <param name="context">What the tabs need from the app.</param>
    /// <param name="report">The page, which shows what an action came to.</param>
    public UnmatchedTabViewModel(ImportReportContext context, ImportReportViewModel report)
        : base(context)
    {
        this.report = report;
        Pager = new ReportPagerViewModel(context.Localizer, LoadAsync);
        var localizer = context.Localizer;
        Filters =
        [
            new(null, false, localizer.Get("Report_Filter_All")),
            new(PackageUnmatchedReason.NotFound, false, localizer.Get("Unmatched_NotFound")),
            new(null, true, localizer.Get("Unmatched_Skipped")),
            new(PackageUnmatchedReason.FolderNotInLibrary, false, localizer.Get("Unmatched_NoFolder")),
        ];
        Filter = Filters[0];
    }

    /// <summary>Gets the pages of the list.</summary>
    public ReportPagerViewModel Pager { get; }

    /// <summary>Gets the reasons to filter by.</summary>
    public IReadOnlyList<UnmatchedFilter> Filters { get; }

    /// <summary>Gets or sets the filter.</summary>
    [ObservableProperty]
    public partial UnmatchedFilter Filter { get; set; }

    /// <summary>Gets "1,893 items in the package have no file in your library".</summary>
    [ObservableProperty]
    public partial string Header { get; private set; } = string.Empty;

    /// <summary>Gets whether no item at all is unmatched.</summary>
    [ObservableProperty]
    public partial bool IsNone { get; private set; }

    private PackageImportItemFilter ItemFilter => new(PackageImportTab.Unmatched, Reason: Filter.Reason, Skipped: Filter.Skipped);

    /// <summary>Goes back to the first page.</summary>
    public void Forget() => Pager.Reset();

    /// <inheritdoc />
    protected override string? NoMatchesKey() => IsNone ? null : "Report_Filter_None";

    /// <inheritdoc />
    protected override async Task<ReportTabContent> ReadAsync(IOpenLibrary library, CancellationToken cancellationToken)
    {
        var store = library.ImportReport;
        var all = await store.CountItemsAsync(new(PackageImportTab.Unmatched), cancellationToken);
        var filter = ItemFilter;
        var count = await store.CountItemsAsync(filter, cancellationToken);
        var entries = await store.GetItemsAsync(filter, Pager.OffsetOf(count), ReportPagerViewModel.PageSize, cancellationToken);
        return new([.. entries.Select(entry => Row(entry.Item))], () =>
        {
            Header = Context.Localizer.Counted("Unmatched_Header", all);
            IsNone = all == 0;
            filtered = count;
            Pager.SetCount(count);
        });
    }

    private static string PackageFolder(PackageImportItem item)
    {
        var slash = item.RelativePath.LastIndexOf('/');
        return slash < 0 ? item.FolderLabel : $"{item.FolderLabel}\\{item.RelativePath[..slash].Replace('/', '\\')}";
    }

    private UnmatchedRowViewModel Row(PackageImportItem item)
    {
        var skipped = item.Decision == PackageItemDecision.Skip;
        return new UnmatchedRowViewModel
        {
            PackageItemId = item.PackageItemId,
            Name = item.FileName,
            Folder = PackageFolder(item),
            Size = Format.FileSize(item.SizeBytes),
            Reason = Context.Localizer.Get(skipped
                ? "Unmatched_Skipped"
                : item.Reason == PackageUnmatchedReason.FolderNotInLibrary ? "Unmatched_NoFolder" : "Unmatched_NotFound"),
            IsSkipped = skipped,
        };
    }

    // Every item of the filter, not only the page shown.
    private async Task<IReadOnlyList<UnmatchedRowViewModel>> AllAsync()
    {
        if (Context.Session.Current is not { } library || filtered == 0)
        {
            return [];
        }

        var entries = await library.ImportReport.GetItemsAsync(ItemFilter, 0, filtered);
        return [.. entries.Select(entry => Row(entry.Item))];
    }

    private IReadOnlyList<string> Columns =>
    [
        Context.Localizer.Get("Unmatched_Column_Name"),
        Context.Localizer.Get("Unmatched_Column_Folder"),
        Context.Localizer.Get("Unmatched_Column_Size"),
        Context.Localizer.Get("Unmatched_Column_Reason"),
    ];

    partial void OnFilterChanged(UnmatchedFilter oldValue, UnmatchedFilter newValue)
    {
        if (oldValue is null)
        {
            // The constructor's: the page loads a tab when it shows it.
            return;
        }

        Pager.Reset();
        _ = LoadAsync();
    }

    [RelayCommand]
    private async Task CopyListAsync()
    {
        if (Context.Clipboard is not { } clipboard)
        {
            return;
        }

        var text = new StringBuilder().AppendJoin('\t', Columns).AppendLine();
        foreach (var row in await AllAsync())
        {
            text.AppendJoin('\t', row.Name, row.Folder, row.Size, row.Reason).AppendLine();
        }

        await clipboard.SetTextAsync(text.ToString());
        report.ShowMessage(Context.Localizer.Get("Unmatched_Copied"), isProblem: false);
    }

    [RelayCommand]
    private async Task SaveListAsync()
    {
        var localizer = Context.Localizer;
        if (Context.Files is not { } files
            || await files.PickSaveFileAsync(new SaveFileRequest(
                localizer.Get("Unmatched_SaveList_Title"),
                localizer.Get("Unmatched_SaveList_FileName"),
                [new FileTypeFilter(localizer.Get("Export_FileType_Csv"), ["*.csv"])])) is not { } path)
        {
            return;
        }

        var rows = await AllAsync();
        try
        {
            await using var stream = File.Create(path);
            await using var writer = FlatExportFile.StartCsv(stream, Columns);
            foreach (var row in rows)
            {
                FlatExportFile.WriteCsvRow(writer, [row.Name, row.Folder, row.Size, row.Reason]);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            report.ShowMessage(localizer.Get("Unmatched_SaveFailed"), isProblem: true);
        }
    }

    [RelayCommand]
    private Task ReviewAgainAsync(UnmatchedRowViewModel row) => row.IsSkipped
        ? report.RunAsync(async () => report.ShowResult(await Context.Sender.Send(new DecidePackageMatchesCommand([row.PackageItemId], PackageItemDecision.None))))
        : Task.CompletedTask;
}
