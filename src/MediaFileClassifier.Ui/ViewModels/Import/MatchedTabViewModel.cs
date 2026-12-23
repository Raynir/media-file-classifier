using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Import;

/// <summary>How many items one kind of match brought.</summary>
/// <param name="MatchedBy">The kind of match.</param>
/// <param name="Count">The count, formatted.</param>
/// <param name="What">What happened to them.</param>
public sealed record MatchSummaryRow(string MatchedBy, string Count, string What);

/// <summary>An item the import matched.</summary>
public sealed class MatchedRowViewModel : ReportRowViewModel
{
    /// <summary>Gets the package item.</summary>
    public required Guid PackageItemId { get; init; }

    /// <inheritdoc />
    public override object RowKey => PackageItemId;

    /// <summary>Gets the file's name.</summary>
    public required string Name { get; init; }

    /// <summary>Gets the file's folder.</summary>
    public required string Folder { get; init; }

    /// <summary>Gets what the merge changed, one short text each.</summary>
    public required IReadOnlyList<string> Chips { get; init; }

    /// <summary>Gets whether nothing changed.</summary>
    public bool IsUnchanged => Chips.Count == 0;

    /// <summary>Gets every library item the package item went to.</summary>
    public required IReadOnlyList<Domain.Identity.Id<Domain.Media.MediaItem>> AllItemIds { get; init; }
}

/// <summary>
/// The Matched tab (E07-S09 section 5.1): the counts by kind of match, and the matched items a page at a time.
/// </summary>
public sealed partial class MatchedTabViewModel : ReportTabViewModel
{
    private PackageImportOverview? overview;

    /// <summary>Initializes a new instance of the <see cref="MatchedTabViewModel"/> class.</summary>
    /// <param name="context">What the tabs need from the app.</param>
    public MatchedTabViewModel(ImportReportContext context)
        : base(context) => Pager = new ReportPagerViewModel(context.Localizer, LoadAsync);

    /// <summary>Gets the pages of the item list.</summary>
    public ReportPagerViewModel Pager { get; }

    /// <summary>Gets the counts by kind of match.</summary>
    public ObservableCollection<MatchSummaryRow> Summary { get; } = [];

    /// <summary>Gets or sets whether the items show.</summary>
    [ObservableProperty]
    public partial bool IsListShown { get; set; }

    /// <summary>Gets or sets whether only items with nothing to change show.</summary>
    [ObservableProperty]
    public partial bool ShowsUnchanged { get; set; }

    /// <summary>Gets or sets whether only changed items show: the default.</summary>
    public bool ShowsChanged
    {
        get => !ShowsUnchanged;
        set => ShowsUnchanged = !value;
    }

    /// <summary>Gets "Show items (46,102)".</summary>
    public string ShowItemsText => Context.Localizer.Format("Report_ShowItems", Format.Number(overview?.MatchedCount ?? 0));

    private PackageImportItemFilter Filter => new(PackageImportTab.Matched, Changed: !ShowsUnchanged);

    /// <summary>
    /// Takes the report's counts.
    /// </summary>
    /// <param name="report">The report.</param>
    public void Show(PackageImportOverview report)
    {
        ArgumentNullException.ThrowIfNull(report);

        overview = report;
        var matched = report.ItemCounts.Where(count => count.Tab == PackageImportTab.Matched).ToList();
        int Of(params PackageMatchKind[] kinds) =>
            matched.Where(count => count.Outcome == PackageMatchOutcome.Matched && kinds.Contains(count.Kind)).Sum(count => count.Count);
        var confirmed = matched.Where(count => count.Outcome == PackageMatchOutcome.NeedsReview).Sum(count => count.Count);
        var localizer = Context.Localizer;
        var merged = localizer.Get("Report_Match_Merged");

        Summary.Clear();
        Summary.Add(new(localizer.Get("Report_Match_Id"), Format.Number(Of(PackageMatchKind.SameId)), merged));
        Summary.Add(new(localizer.Get("Report_Match_Hash"), Format.Number(Of(PackageMatchKind.ContentHash)), merged));
        Summary.Add(new(localizer.Get("Report_Match_Fingerprint"), Format.Number(Of(PackageMatchKind.Fingerprint)), merged));
        if (confirmed > 0)
        {
            Summary.Add(new(localizer.Get("Report_Match_Confirmed"), Format.Number(confirmed), localizer.Get("Report_Match_Confirmed_What")));
        }

        OnPropertyChanged(nameof(ShowItemsText));
    }

    /// <inheritdoc />
    protected override string? NoMatchesKey() =>
        !IsListShown ? null
        : ShowsUnchanged ? "Report_Filter_None"
        : overview?.ConflictCounts.Values.Sum() > 0 ? "Report_Matched_NoneChanged_Conflicts"
        : "Report_Matched_NoneChanged";

    /// <inheritdoc />
    protected override async Task<ReportTabContent> ReadAsync(IOpenLibrary library, CancellationToken cancellationToken)
    {
        if (!IsListShown)
        {
            return new([]);
        }

        var filter = Filter;
        var count = await library.ImportReport.CountItemsAsync(filter, cancellationToken);
        var entries = await library.ImportReport.GetItemsAsync(filter, Pager.OffsetOf(count), ReportPagerViewModel.PageSize, cancellationToken);
        var ids = entries.SelectMany(entry => entry.Matches.Select(match => match.ItemId)).Distinct().ToList();
        var (items, locations) = await ReadItemsAsync(library, ids, cancellationToken);
        return new([.. entries.Select(entry => Row(entry, items, locations))], () => Pager.SetCount(count));
    }

    private MatchedRowViewModel Row(
        PackageImportEntry entry,
        IReadOnlyDictionary<Domain.Identity.Id<Domain.Media.MediaItem>, Domain.Media.MediaItem> items,
        IReadOnlyDictionary<Domain.Identity.Id<Domain.Media.MediaItem>, UseCases.Browsing.ItemLocation.ItemLocation> locations)
    {
        var present = entry.Matches.OrderBy(match => match.Rank).Where(match => items.ContainsKey(match.ItemId)).ToList();
        var first = present.Count > 0 ? items[present[0].ItemId] : null;
        var name = first?.Path.FileName ?? entry.Item.FileName;
        var folder = first is null ? Context.Localizer.Get("Report_Gone") : FolderText(locations.GetValueOrDefault(first.Id));
        if (present.Count > 1)
        {
            name = Context.Localizer.Format("Report_AndMore", name, Format.Number(present.Count - 1));
        }

        return new MatchedRowViewModel
        {
            PackageItemId = entry.Item.PackageItemId,
            ItemId = first?.Id,
            MediaType = first?.MediaType ?? entry.Item.MediaType ?? Domain.Media.MediaType.Image,
            FileModifiedAt = first?.FileModifiedAt ?? default,
            Name = name,
            Folder = folder,
            Chips = Chips(entry.Matches),
            AllItemIds = [.. present.Select(match => match.ItemId)],
        };
    }

    private List<string> Chips(IReadOnlyList<PackageImportMatch> matches)
    {
        var localizer = Context.Localizer;
        var kinds = matches.Aggregate(PackageItemChangeKinds.None, (all, match) => all | match.Changes);
        var chips = new List<string>();
        var tags = matches.Sum(match => match.TagsAdded);
        if (tags > 0)
        {
            chips.Add(localizer.Format("Report_Chip_Tags", Format.Number(tags)));
        }
        else if (kinds.HasFlag(PackageItemChangeKinds.Tags))
        {
            chips.Add(localizer.Get("Report_Chip_TagsChanged"));
        }

        foreach (var field in matches.SelectMany(match => match.Fields).Distinct())
        {
            chips.Add(FieldNames.Of(localizer, field));
        }

        if (kinds.HasFlag(PackageItemChangeKinds.Favorite))
        {
            chips.Add(localizer.Get("Report_Chip_Favorite"));
        }

        var collections = matches.Sum(match => match.CollectionsAdded);
        if (collections > 0)
        {
            chips.Add(localizer.Format("Report_Chip_Collections", Format.Number(collections)));
        }

        if (kinds.HasFlag(PackageItemChangeKinds.AiResults))
        {
            chips.Add(localizer.Get("Report_Chip_Ai"));
        }

        if (kinds.HasFlag(PackageItemChangeKinds.ReviewStatus) || kinds.HasFlag(PackageItemChangeKinds.ReturnedToReview))
        {
            chips.Add(localizer.Get("Report_Chip_Review"));
        }

        if (chips.Count == 0 && kinds != PackageItemChangeKinds.None)
        {
            chips.Add(localizer.Get("Report_Chip_Other"));
        }

        return chips;
    }

    partial void OnIsListShownChanged(bool value) => _ = LoadAsync();

    partial void OnShowsUnchangedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowsChanged));
        Pager.Reset();
        _ = LoadAsync();
    }

    [RelayCommand]
    private async Task ShowInLibraryAsync(MatchedRowViewModel row)
    {
        if (row.ItemId is { } id)
        {
            await Context.Library.ShowAsync(id);
        }
    }

    // The items of the page shown (DNEW-30).
    [RelayCommand]
    private async Task SelectInLibraryAsync()
    {
        var ids = Rows.OfType<MatchedRowViewModel>().SelectMany(row => row.AllItemIds).Distinct().ToList();
        if (ids.Count > 0)
        {
            await Context.Library.SelectAsync(ids);
        }
    }
}
