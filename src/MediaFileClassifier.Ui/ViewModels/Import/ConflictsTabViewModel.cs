using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.LibraryPackages.ImportReport;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;

namespace MediaFileClassifier.Ui.ViewModels.Import;

/// <summary>One field in conflict: yours and the incoming value.</summary>
public sealed partial class ConflictFieldViewModel : ViewModelBase
{
    private readonly Action<ConflictFieldViewModel> picked;
    private readonly bool ready;

    /// <summary>Initializes a new instance of the <see cref="ConflictFieldViewModel"/> class.</summary>
    /// <param name="takeIncoming">What the user picked before.</param>
    /// <param name="picked">Told when the user picks.</param>
    public ConflictFieldViewModel(bool takeIncoming, Action<ConflictFieldViewModel> picked)
    {
        this.picked = picked;
        TakeIncoming = takeIncoming;
        ready = true;
    }

    /// <summary>Gets the stored conflict's ID.</summary>
    public required long ConflictId { get; init; }

    /// <summary>Gets the field's name.</summary>
    public required string Label { get; init; }

    /// <summary>Gets the radio buttons' group, one per conflict.</summary>
    public string Group => "conflict-" + ConflictId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Gets your value.</summary>
    public required string Yours { get; init; }

    /// <summary>Gets the incoming value.</summary>
    public required string Incoming { get; init; }

    /// <summary>Gets when the incoming side changed it, or empty.</summary>
    public required string IncomingChanged { get; init; }

    /// <summary>Gets whether the incoming value can be picked: not for a file that left the library.</summary>
    public required bool CanTakeIncoming { get; init; }

    /// <summary>Gets "Keep yours: {value}".</summary>
    public required string YoursName { get; init; }

    /// <summary>Gets "Take incoming: {value}".</summary>
    public required string IncomingName { get; init; }

    /// <summary>Gets or sets whether the incoming value is picked.</summary>
    [ObservableProperty]
    public partial bool TakeIncoming { get; set; }

    /// <summary>Gets or sets whether your value stays: the default.</summary>
    public bool KeepYours
    {
        get => !TakeIncoming;
        set => TakeIncoming = !value;
    }

    partial void OnTakeIncomingChanged(bool value)
    {
        OnPropertyChanged(nameof(KeepYours));
        if (ready)
        {
            picked(this);
        }
    }
}

/// <summary>The conflicts of one item.</summary>
public sealed class ConflictCardViewModel : ReportRowViewModel
{
    /// <summary>Gets the library item the conflicts are on, also when it is gone.</summary>
    public required Id<MediaItem> ConflictItemId { get; init; }

    /// <inheritdoc />
    public override object RowKey => ConflictItemId;

    /// <summary>Gets the file's name and folder.</summary>
    public required string Title { get; init; }

    /// <summary>Gets the fields.</summary>
    public required IReadOnlyList<ConflictFieldViewModel> Fields { get; init; }

    /// <summary>Gets "{file}, {n} conflicts".</summary>
    public required string AccessibleName { get; init; }
}

/// <summary>A choice of the Conflicts field filter.</summary>
/// <param name="Id">"all", "description", "favorite", "review" or "tags".</param>
/// <param name="Label">Its name.</param>
public sealed record ConflictFilter(string Id, string Label)
{
    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>
/// The Conflicts tab (E07-S09 section 5.4): the fields where both sides differ. Yours stays until the incoming value
/// is picked and applied.
/// </summary>
public sealed partial class ConflictsTabViewModel : ReportTabViewModel
{
    private readonly HashSet<long> incoming = [];
    private readonly ImportReportViewModel report;
    private List<ImportConflictEntry> open = [];
    private Dictionary<Id<MediaItem>, (MediaItem Item, string Folder)> files = [];

    /// <summary>Initializes a new instance of the <see cref="ConflictsTabViewModel"/> class.</summary>
    /// <param name="context">What the tabs need from the app.</param>
    /// <param name="report">The page, which shows what an action came to.</param>
    public ConflictsTabViewModel(ImportReportContext context, ImportReportViewModel report)
        : base(context)
    {
        this.report = report;
        Pager = new ReportPagerViewModel(context.Localizer, LoadAsync);
        var localizer = context.Localizer;
        Filters =
        [
            new("all", localizer.Get("Report_Filter_All")),
            new("description", localizer.Get("Details_Description")),
            new("favorite", localizer.Get("Report_Chip_Favorite")),
            new("review", localizer.Get("Conflicts_Filter_Review")),
            new("tags", localizer.Get("Conflicts_Filter_Tags")),
        ];
        Filter = Filters[0];
    }

    /// <summary>Gets the pages of the cards.</summary>
    public ReportPagerViewModel Pager { get; }

    /// <summary>Gets the field filters.</summary>
    public IReadOnlyList<ConflictFilter> Filters { get; }

    /// <summary>Gets or sets the field filter.</summary>
    [ObservableProperty]
    public partial ConflictFilter Filter { get; set; }

    /// <summary>Gets or sets the text the file name must contain.</summary>
    [ObservableProperty]
    public partial string Search { get; set; } = string.Empty;

    /// <summary>Gets "41 conflicts — your value is kept until you choose".</summary>
    [ObservableProperty]
    public partial string Header { get; private set; } = string.Empty;

    /// <summary>Gets whether there are no conflicts at all.</summary>
    [ObservableProperty]
    public partial bool IsNone { get; private set; }

    /// <summary>Gets "Apply 2 changes": the fields with a picked incoming value.</summary>
    public string ApplyText => incoming.Count == 1
        ? Context.Localizer.Get("Conflicts_Apply_One")
        : Context.Localizer.Format("Conflicts_Apply", Format.Number(incoming.Count));

    /// <summary>Forgets every pick, e.g. for another report.</summary>
    public void Forget()
    {
        incoming.Clear();
        Pager.Reset();
        PicksChanged();
    }

    /// <inheritdoc />
    protected override string? NoMatchesKey() => IsNone ? null : "Report_Filter_None";

    /// <inheritdoc />
    protected override async Task<ReportTabContent> ReadAsync(IOpenLibrary library, CancellationToken cancellationToken)
    {
        var entries = await Context.Sender.Send(new GetImportConflictsQuery(), cancellationToken);
        List<ImportConflictEntry> found = [.. entries.Where(entry => entry.Conflict.Decision == PackageConflictDecision.None)];
        var ids = found.Where(entry => entry.Item is not null).Select(entry => entry.Conflict.ItemId).Distinct().ToList();
        var (items, locations) = await ReadItemsAsync(library, ids, cancellationToken);
        var known = items.ToDictionary(pair => pair.Key, pair => (pair.Value, FolderText(locations.GetValueOrDefault(pair.Key))));

        var cards = Filtered(found, known).GroupBy(entry => entry.Conflict.ItemId).ToList();
        IReadOnlyList<ViewModelBase> rows = [.. cards.Skip(Pager.OffsetOf(cards.Count)).Take(ReportPagerViewModel.PageSize).Select(card => Card(card, known))];
        return new(rows, () =>
        {
            open = found;
            files = known;
            incoming.IntersectWith(open.Where(entry => entry.CanTakeIncoming).Select(entry => entry.Conflict.Id));
            Header = Context.Localizer.Counted("Conflicts_Header", open.Count);
            IsNone = open.Count == 0;
            Pager.SetCount(cards.Count);
            PicksChanged();
        });
    }

    private static bool Matches(ImportConflictEntry entry, string filter) => filter switch
    {
        "description" => entry.Conflict.Field == DescriptiveField.Description,
        "favorite" => entry.Conflict.Kind == PackageConflictKind.Favorite,
        "review" => entry.Conflict.Kind == PackageConflictKind.ReviewStatus,
        "tags" => entry.Conflict.Kind == PackageConflictKind.Tag,
        _ => true,
    };

    private IEnumerable<ImportConflictEntry> Filtered(List<ImportConflictEntry> entries, Dictionary<Id<MediaItem>, (MediaItem Item, string Folder)> known) => entries.Where(entry =>
        Matches(entry, Filter.Id)
        && (Search.Length == 0
            || (known.TryGetValue(entry.Conflict.ItemId, out var file) && file.Item.Path.FileName.Contains(Search, StringComparison.CurrentCultureIgnoreCase))));

    private ConflictCardViewModel Card(IGrouping<Id<MediaItem>, ImportConflictEntry> card, Dictionary<Id<MediaItem>, (MediaItem Item, string Folder)> files)
    {
        var known = files.TryGetValue(card.Key, out var file);
        return new ConflictCardViewModel
        {
            ConflictItemId = card.Key,
            ItemId = known ? card.Key : null,
            MediaType = known ? file.Item.MediaType : MediaType.Image,
            FileModifiedAt = known ? file.Item.FileModifiedAt : default,
            Title = known ? $"{file.Item.Path.FileName} — {file.Folder}" : Context.Localizer.Get("Report_Gone"),
            Fields = [.. card.Select(Field)],
            AccessibleName = Context.Localizer.Counted(
                "Conflicts_Card_Name",
                card.Count(),
                known ? file.Item.Path.FileName : Context.Localizer.Get("Report_Gone"),
                Format.Number(card.Count())),
        };
    }

    private ConflictFieldViewModel Field(ImportConflictEntry entry)
    {
        var conflict = entry.Conflict;
        var localizer = Context.Localizer;
        var (label, yours, theirs) = conflict.Kind switch
        {
            PackageConflictKind.Tag => (
                localizer.Format("Conflicts_Tag", conflict.Tag?.ToString() ?? string.Empty),
                localizer.Get(entry.CurrentFlag == true ? "Conflicts_HasTag" : "Conflicts_NoTag"),
                localizer.Get(conflict.IncomingFlag == true ? "Conflicts_HasTag" : "Conflicts_NoTag")),
            PackageConflictKind.Favorite => (
                localizer.Get("Report_Chip_Favorite"),
                localizer.Get(entry.CurrentFlag == true ? "Conflicts_Favorite" : "Conflicts_NotFavorite"),
                localizer.Get(conflict.IncomingFlag == true ? "Conflicts_Favorite" : "Conflicts_NotFavorite")),
            PackageConflictKind.ReviewStatus => (
                localizer.Get("Conflicts_Filter_Review"),
                Review(entry.CurrentFlag == true, entry.CurrentOutcome),
                Review(conflict.IncomingFlag == true, conflict.IncomingOutcome)),
            PackageConflictKind.CustomField => (
                entry.CustomField?.Name ?? string.Empty,
                Custom(entry.CurrentCustomValue),
                Custom(entry.IncomingCustomValue)),
            _ => (
                conflict.Field is { } field ? FieldNames.Of(localizer, field) : string.Empty,
                entry.CurrentValue?.Text ?? string.Empty,
                conflict.Incoming?.Text ?? string.Empty),
        };

        return new ConflictFieldViewModel(incoming.Contains(conflict.Id), Picked)
        {
            ConflictId = conflict.Id,
            CanTakeIncoming = entry.CanTakeIncoming,
            Label = label,
            Yours = yours,
            Incoming = theirs,
            YoursName = localizer.Format("Conflicts_YoursName", yours),
            IncomingName = localizer.Format("Conflicts_IncomingName", theirs),
            IncomingChanged = conflict.IncomingChangedAt is { } at ? localizer.Format("Conflicts_Changed", Format.Date(at)) : string.Empty,
        };
    }

    private static string Custom(CustomFieldValue? value) =>
        value is null ? string.Empty : CustomFieldFormat.ToText(value, System.Globalization.CultureInfo.CurrentCulture);

    private string Review(bool reviewed, ReviewOutcome? outcome) => Context.Localizer.Get(
        !reviewed ? "Conflicts_Unreviewed" : outcome == ReviewOutcome.Edited ? "Conflicts_Reviewed_Edited" : "Conflicts_Reviewed");

    private void Picked(ConflictFieldViewModel field)
    {
        if (field.TakeIncoming)
        {
            incoming.Add(field.ConflictId);
        }
        else
        {
            incoming.Remove(field.ConflictId);
        }

        PicksChanged();
    }

    private void PicksChanged()
    {
        OnPropertyChanged(nameof(ApplyText));
        ApplyCommand.NotifyCanExecuteChanged();
    }

    partial void OnFilterChanged(ConflictFilter oldValue, ConflictFilter newValue)
    {
        if (oldValue is null)
        {
            // The constructor's: the page loads a tab when it shows it.
            return;
        }

        Pager.Reset();
        _ = LoadAsync();
    }

    partial void OnSearchChanged(string value)
    {
        Pager.Reset();
        _ = LoadAsync();
    }

    // The bulk buttons pick for every card the filters show, on all pages.
    [RelayCommand]
    private Task KeepMineAsync() => PickAsync(_ => false);

    [RelayCommand]
    private Task TakeIncomingAsync() => PickAsync(_ => true);

    // Sides without a date keep yours.
    [RelayCommand]
    private Task TakeNewerAsync() => PickAsync(entry =>
        entry.Conflict.IncomingChangedAt is { } theirs && entry.CurrentChangedAt is { } yours && theirs > yours);

    private Task PickAsync(Func<ImportConflictEntry, bool> take)
    {
        foreach (var entry in Filtered(open, files))
        {
            // A removed file or custom field takes nothing, and a removed file in a pick would have the whole batch refused.
            if (entry.CanTakeIncoming && take(entry))
            {
                incoming.Add(entry.Conflict.Id);
            }
            else
            {
                incoming.Remove(entry.Conflict.Id);
            }
        }

        PicksChanged();
        return LoadAsync();
    }

    private bool CanApply() => incoming.Count > 0;

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        var ids = incoming.ToList();
        await report.RunAsync(async () =>
        {
            var result = await Context.Sender.Send(new ResolvePackageConflictsCommand(ids, PackageConflictDecision.TakeIncoming));
            if (report.ShowResult(result))
            {
                incoming.Clear();
                report.ShowMessage(Context.Localizer.Counted("Conflicts_Applied", ids.Count), isProblem: false);
            }
        });
        PicksChanged();
    }

    [RelayCommand]
    private async Task ShowInLibraryAsync(ConflictCardViewModel card)
    {
        if (card.ItemId is { } id)
        {
            await Context.Library.ShowAsync(id);
        }
    }
}
