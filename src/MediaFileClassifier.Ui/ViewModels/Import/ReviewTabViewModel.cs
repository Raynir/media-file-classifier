using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.LibraryPackages.ImportReport;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;

namespace MediaFileClassifier.Ui.ViewModels.Import;

/// <summary>A package item whose match the user has to confirm.</summary>
public sealed partial class ReviewRowViewModel : ReportRowViewModel
{
    private readonly Action<ReviewRowViewModel> decided;
    private bool quiet;

    /// <summary>Initializes a new instance of the <see cref="ReviewRowViewModel"/> class.</summary>
    /// <param name="decision">What the user picked before, when the page was shown earlier.</param>
    /// <param name="decided">Told when the user picks.</param>
    public ReviewRowViewModel(PackageItemDecision decision, Action<ReviewRowViewModel> decided)
    {
        this.decided = decided;
        quiet = true;
        IsMerge = decision == PackageItemDecision.Merge;
        IsSkip = decision == PackageItemDecision.Skip;
        quiet = false;
    }

    /// <summary>Gets the package item.</summary>
    public required Guid PackageItemId { get; init; }

    /// <inheritdoc />
    public override object RowKey => PackageItemId;

    /// <summary>Gets every library file it matches.</summary>
    public required IReadOnlyList<Id<MediaItem>> Candidates { get; init; }

    /// <summary>Gets the package file's name.</summary>
    public required string PackageName { get; init; }

    /// <summary>Gets the package file's size, date and tag count.</summary>
    public required string PackageFacts { get; init; }

    /// <summary>Gets the package's description, or empty.</summary>
    public required string Description { get; init; }

    /// <summary>Gets the library file's name.</summary>
    public required string LibraryName { get; init; }

    /// <summary>Gets the library file's folder, size and date.</summary>
    public required string LibraryFacts { get; init; }

    /// <summary>Gets "Look-alike 98%" or "Name and size", and how many other files match.</summary>
    public required string MatchText { get; init; }

    /// <summary>Gets "{package file}, matches {library file}, look-alike 98 percent".</summary>
    public required string Phrase { get; init; }

    /// <summary>Gets the words for no decision, Merge and Skip.</summary>
    public required (string None, string Merge, string Skip) DecisionWords { get; init; }

    /// <summary>Gets Merge's screen-reader name.</summary>
    public required string MergeName { get; init; }

    /// <summary>Gets Skip's screen-reader name.</summary>
    public required string SkipName { get; init; }

    /// <summary>Gets the row's screen-reader name, which ends with the decision.</summary>
    public string AccessibleName => $"{Phrase}, {(IsMerge ? DecisionWords.Merge : IsSkip ? DecisionWords.Skip : DecisionWords.None)}";

    /// <summary>Gets or sets whether Merge is picked.</summary>
    [ObservableProperty]
    public partial bool IsMerge { get; set; }

    /// <summary>Gets or sets whether Skip is picked.</summary>
    [ObservableProperty]
    public partial bool IsSkip { get; set; }

    /// <summary>Gets the pick.</summary>
    public PackageItemDecision Decision => IsMerge ? PackageItemDecision.Merge : IsSkip ? PackageItemDecision.Skip : PackageItemDecision.None;

    partial void OnIsMergeChanged(bool value) => Picked(value, () => IsSkip = false);

    partial void OnIsSkipChanged(bool value) => Picked(value, () => IsMerge = false);

    private void Picked(bool value, Action clearOther)
    {
        if (quiet)
        {
            return;
        }

        if (value)
        {
            quiet = true;
            clearOther();
            quiet = false;
        }

        OnPropertyChanged(nameof(AccessibleName));
        decided(this);
    }
}

/// <summary>A choice of the Needs review filter.</summary>
/// <param name="Kind">The kind of match, or <see langword="null"/> for all.</param>
/// <param name="Label">Its name.</param>
public sealed record ReviewFilter(PackageMatchKind? Kind, string Label)
{
    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>
/// The Needs review tab (E07-S09 section 5.2): the uncertain matches, a decision for each, and applying them.
/// </summary>
public sealed partial class ReviewTabViewModel : ReportTabViewModel
{
    /// <summary>
    /// Gets or sets how the view tells which row has the focus, itself or one of its buttons, for the Merge and Skip
    /// commands. The result is <c>null</c> when no row has it.
    /// </summary>
    public Func<ReviewRowViewModel?>? FocusedRow { get; set; }

    // What was picked and not applied yet, over all pages.
    private readonly Dictionary<Guid, (PackageItemDecision Decision, IReadOnlyList<Id<MediaItem>> Candidates)> picks = [];
    private readonly ImportReportViewModel report;
    private int filtered;

    /// <summary>Gets whether no match waits for review at all.</summary>
    [ObservableProperty]
    public partial bool IsNone { get; private set; }

    /// <summary>Initializes a new instance of the <see cref="ReviewTabViewModel"/> class.</summary>
    /// <param name="context">What the tabs need from the app.</param>
    /// <param name="report">The page, which shows what a decision came to.</param>
    public ReviewTabViewModel(ImportReportContext context, ImportReportViewModel report)
        : base(context)
    {
        this.report = report;
        Pager = new ReportPagerViewModel(context.Localizer, LoadAsync);
        var localizer = context.Localizer;
        Filters =
        [
            new(null, localizer.Get("Report_Filter_All")),
            new(PackageMatchKind.LookAlike, localizer.Get("Review_Filter_Lookalike")),
            new(PackageMatchKind.NameAndMetadata, localizer.Get("Review_NameSize")),
        ];
        Filter = Filters[0];
    }

    /// <summary>Gets the pages of the list.</summary>
    public ReportPagerViewModel Pager { get; }

    /// <summary>Gets the kinds of match to filter by.</summary>
    public IReadOnlyList<ReviewFilter> Filters { get; }

    /// <summary>Gets or sets the filter.</summary>
    [ObservableProperty]
    public partial ReviewFilter Filter { get; set; }

    /// <summary>Gets "218 matches need your review".</summary>
    [ObservableProperty]
    public partial string Header { get; private set; } = string.Empty;

    /// <summary>Gets Merge all's screen-reader name, with how many the filter shows.</summary>
    [ObservableProperty]
    public partial string MergeAllName { get; private set; } = string.Empty;

    /// <summary>Gets "Apply 3 decisions".</summary>
    public string ApplyText => picks.Count == 1
        ? Context.Localizer.Get("Review_Apply_One")
        : Context.Localizer.Format("Review_Apply", Format.Number(picks.Count));

    private PackageImportItemFilter ItemFilter => new(PackageImportTab.NeedsReview, Filter.Kind);

    /// <summary>Forgets every pick, e.g. for another report.</summary>
    public void Forget()
    {
        picks.Clear();
        Pager.Reset();
        PicksChanged();
    }

    /// <inheritdoc />
    protected override string? NoMatchesKey() => IsNone ? null : "Report_Filter_None";

    /// <inheritdoc />
    protected override async Task<ReportTabContent> ReadAsync(IOpenLibrary library, CancellationToken cancellationToken)
    {
        var store = library.ImportReport;
        var all = await store.CountItemsAsync(new(PackageImportTab.NeedsReview), cancellationToken);
        var filter = ItemFilter;
        var count = await store.CountItemsAsync(filter, cancellationToken);
        var entries = await store.GetItemsAsync(filter, Pager.OffsetOf(count), ReportPagerViewModel.PageSize, cancellationToken);
        var details = await Context.Sender.Send(new GetPackageReviewDetailsQuery([.. entries.Select(entry => entry.Item.PackageItemId)]), cancellationToken);
        var (items, locations) = await ReadItemsAsync(library, [.. entries.SelectMany(entry => entry.Matches.Select(match => match.ItemId)).Distinct()], cancellationToken);

        var localizer = Context.Localizer;
        var rows = new List<ViewModelBase>();
        foreach (var entry in entries)
        {
            var item = entry.Item;
            var candidates = Present(entry, items);
            var first = candidates.Count > 0 ? items[candidates[0]] : null;
            var facts = new List<string> { Format.FileSize(item.SizeBytes), Format.Date(item.FileModifiedAt) };
            var description = string.Empty;
            if (details.Items.TryGetValue(item.PackageItemId, out var detail))
            {
                facts.Add(localizer.Format("Review_Tags", Format.Number(detail.TagCount)));
                description = detail.Description ?? string.Empty;
            }

            var match = item.Kind == PackageMatchKind.LookAlike
                ? localizer.Format("Review_Lookalike", Format.Number(item.Similarity ?? 0))
                : localizer.Get("Review_NameSize");
            if (candidates.Count > 1)
            {
                match += " · " + localizer.Counted("Review_AlsoMatches", candidates.Count - 1);
            }

            var libraryName = first?.Path.FileName ?? localizer.Get("Report_Gone");
            var kind = item.Kind == PackageMatchKind.LookAlike
                ? localizer.Format("Review_Row_Lookalike", Format.Number(item.Similarity ?? 0))
                : localizer.Get("Review_NameSize");

            var pick = picks.TryGetValue(item.PackageItemId, out var picked) ? picked.Decision : PackageItemDecision.None;
            rows.Add(new ReviewRowViewModel(pick, Picked)
            {
                PackageItemId = item.PackageItemId,
                Candidates = candidates,
                ItemId = first?.Id,
                MediaType = first?.MediaType ?? item.MediaType ?? MediaType.Image,
                FileModifiedAt = first?.FileModifiedAt ?? default,
                PackageName = item.FileName,
                PackageFacts = string.Join(" · ", facts),
                Description = description,
                LibraryName = libraryName,
                LibraryFacts = first is null ? string.Empty : string.Join(" · ", FolderText(locations.GetValueOrDefault(first.Id)), Format.FileSize(first.SizeBytes), Format.Date(first.FileModifiedAt)),
                MatchText = match,
                Phrase = localizer.Format("Review_Row_Name", item.FileName, libraryName, kind),
                DecisionWords = (localizer.Get("Review_Row_Undecided"), localizer.Get("Review_Row_Merge"), localizer.Get("Review_Row_Skip")),
                MergeName = localizer.Format("Review_MergeName", item.FileName, libraryName),
                SkipName = localizer.Format("Review_SkipName", item.FileName),
            });
        }

        return new(rows, () =>
        {
            Header = localizer.Counted("Review_Header", all);
            IsNone = all == 0;
            filtered = count;
            MergeAllName = localizer.Counted("Review_MergeAll_Name", count);
            Pager.SetCount(count);
            report.ShowPackageProblem(details.Outcome);
        });
    }

    // The matched files still in the library, best first: a removed one can't be merged into.
    private static List<Id<MediaItem>> Present(PackageImportEntry entry, IReadOnlyDictionary<Id<MediaItem>, MediaItem> items) =>
    [
        .. entry.Matches.OrderBy(match => match.Rank)
            .Select(match => match.ItemId)
            .Where(id => items.TryGetValue(id, out var item) && item.Status != MediaItemStatus.Excluded),
    ];

    private void Picked(ReviewRowViewModel row)
    {
        if (row.Decision == PackageItemDecision.None || (row.Candidates.Count == 0 && row.Decision == PackageItemDecision.Merge))
        {
            picks.Remove(row.PackageItemId);
        }
        else
        {
            picks[row.PackageItemId] = (row.Decision, row.Candidates);
        }

        PicksChanged();
    }

    private void PicksChanged()
    {
        OnPropertyChanged(nameof(ApplyText));
        ApplyCommand.NotifyCanExecuteChanged();
    }

    partial void OnFilterChanged(ReviewFilter oldValue, ReviewFilter newValue)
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
    private Task MergeAllAsync() => PickAllAsync(PackageItemDecision.Merge, minimum: null);

    [RelayCommand]
    private Task SkipAllAsync() => PickAllAsync(PackageItemDecision.Skip, minimum: null);

    [RelayCommand]
    private Task MergeSimilarAsync(string minimum) => PickAllAsync(PackageItemDecision.Merge, int.Parse(minimum, System.Globalization.CultureInfo.InvariantCulture));

    // Picks for every row the filter shows, on all pages; nothing is merged until Apply.
    private async Task PickAllAsync(PackageItemDecision decision, int? minimum)
    {
        if (Context.Session.Current is not { } library || filtered == 0)
        {
            return;
        }

        var entries = await library.ImportReport.GetItemsAsync(ItemFilter, 0, filtered);
        var (items, _) = await ReadItemsAsync(library, [.. entries.SelectMany(entry => entry.Matches.Select(match => match.ItemId)).Distinct()], CancellationToken.None);

        // A row with no file to merge into takes no Merge pick: nothing would be merged, and the row would stay.
        var chosen = entries
            .Where(entry => minimum is not { } least || (entry.Item.Kind == PackageMatchKind.LookAlike && entry.Item.Similarity >= least))
            .Select(entry => (entry.Item.PackageItemId, Candidates: Present(entry, items)))
            .Where(entry => decision != PackageItemDecision.Merge || entry.Candidates.Count > 0)
            .ToList();
        if (decision == PackageItemDecision.Merge && minimum is null && chosen.Count > ReportPagerViewModel.PageSize && Context.Dialogs is { } dialogs
            && !await dialogs.ConfirmAsync(
                Context.Localizer.Format(
                    Filter.Kind == PackageMatchKind.LookAlike ? "Review_ConfirmMergeAll_Lookalike" : "Review_ConfirmMergeAll",
                    Format.Number(chosen.Count)),
                Context.Localizer.Get("Review_MergeAll"),
                Context.Localizer.Get("Import_Cancel_Button")))
        {
            return;
        }

        foreach (var (packageItemId, candidates) in chosen)
        {
            picks[packageItemId] = (decision, candidates);
        }

        PicksChanged();
        await LoadAsync();
    }

    private bool CanApply() => picks.Count > 0;

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        var skips = picks.Where(pick => pick.Value.Decision == PackageItemDecision.Skip).Select(pick => pick.Key).ToList();
        var merges = picks.Where(pick => pick.Value.Decision == PackageItemDecision.Merge).ToList();
        await report.RunAsync(async () =>
        {
            var applied = 0;
            if (skips.Count > 0)
            {
                var result = await Context.Sender.Send(new DecidePackageMatchesCommand(skips, PackageItemDecision.Skip));
                if (!report.ShowResult(result))
                {
                    return;
                }

                skips.ForEach(id => picks.Remove(id));
                applied += skips.Count;
            }

            // One call for all of them, so the package copy is opened once; each comes with all the files it matches (D076).
            if (merges.Count > 0)
            {
                var result = await report.MergeAsync([.. merges.SelectMany(merge => merge.Value.Candidates.Select(id => new PackageMergePair(merge.Key, id)))]);
                if (result.Outcome is PackageResolveOutcome.Stopped or PackageResolveOutcome.Interrupted)
                {
                    // The picks of the others stay, so Apply goes on with them.
                    foreach (var id in result.MergedPackageItemIds)
                    {
                        picks.Remove(id);
                    }

                    report.ShowMessage(
                        Context.Localizer.Format(
                            result.Outcome == PackageResolveOutcome.Stopped ? "Resolve_Stopped" : "Resolve_Interrupted",
                            Format.Number(result.MergedPackageItemIds.Count),
                            Format.Number(merges.Count)),
                        isProblem: result.Outcome == PackageResolveOutcome.Interrupted);
                    return;
                }

                var done = report.ShowResult(result);

                // With files gone the others were merged all the same, so no pick is left to apply.
                if (done || result.Outcome == PackageResolveOutcome.ItemGone)
                {
                    merges.ForEach(merge => picks.Remove(merge.Key));
                }

                if (!done)
                {
                    return;
                }

                applied += merges.Count;
            }

            report.ShowMessage(applied == 1
                ? Context.Localizer.Get("Review_Applied_One")
                : Context.Localizer.Format("Review_Applied", Format.Number(applied)), isProblem: false);
        });
        PicksChanged();
    }

    [RelayCommand]
    private async Task OpenAsync(ReviewRowViewModel row)
    {
        if (row.ItemId is { } id)
        {
            await Context.Library.OpenAsync(id);
        }
    }
}
