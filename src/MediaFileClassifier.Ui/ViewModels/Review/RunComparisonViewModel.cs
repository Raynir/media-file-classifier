using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Text;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Browsing.ItemDetails;
using MediaFileClassifier.UseCases.Review.CompareRuns;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Review;

/// <summary>
/// The re-analysis comparison of one item (E08-S06-T01): previous AI run, new AI run and the user value, field by
/// field, with the item's preview. Whoever hosts it (the page that takes the browser's place, later Single review)
/// gives it the item and what closing does.
/// </summary>
public sealed partial class RunComparisonViewModel : ViewModelBase, IDisposable
{
    private readonly ISender sender;
    private readonly Localizer localizer;
    private readonly ThumbnailLoader? thumbnails;
    private readonly ILogger logger;
    private Action? close;
    private ThumbnailLease? lease;
    private CancellationTokenSource? loading;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="RunComparisonViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the comparison and details queries.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="thumbnails">Loads the preview, or <see langword="null"/> for none.</param>
    /// <param name="logger">Logs a comparison that couldn't be loaded.</param>
    public RunComparisonViewModel(ISender sender, Localizer localizer, ThumbnailLoader? thumbnails = null, ILogger<RunComparisonViewModel>? logger = null)
    {
        this.sender = sender;
        this.localizer = localizer;
        this.thumbnails = thumbnails;
        this.logger = logger ?? NullLogger<RunComparisonViewModel>.Instance;
    }

    /// <summary>
    /// Gets the item compared, or <see langword="null"/> before <see cref="OpenAsync"/>.
    /// </summary>
    [ObservableProperty]
    public partial Id<MediaItem>? ItemId { get; private set; }

    /// <summary>
    /// Gets the comparison shown, or <see langword="null"/> while loading or when the item has no AI run.
    /// </summary>
    [ObservableProperty]
    public partial RunComparisonView? View { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the comparison is loading.
    /// </summary>
    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    /// <summary>
    /// Gets the page's title, e.g. "Compare · IMG_0412.jpg".
    /// </summary>
    [ObservableProperty]
    public partial string Title { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the item's preview, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial Bitmap? Preview { get; private set; }

    /// <summary>
    /// Gets the header's previous run, e.g. "Previous run: llava-1.5 · 11/14/2026".
    /// </summary>
    [ObservableProperty]
    public partial string PreviousRunText { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the header's new run, e.g. "New run: llava-1.6 · 12/1/2026".
    /// </summary>
    [ObservableProperty]
    public partial string NewRunText { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the rows that need a decision, tinted.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<ComparisonRowViewModel> ChangedRows { get; private set; } = [];

    /// <summary>
    /// Gets the rows whose runs agree, collapsed behind "N fields unchanged".
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnchangedRows), nameof(UnchangedText))]
    public partial IReadOnlyList<ComparisonRowViewModel> UnchangedRows { get; private set; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether the unchanged rows are expanded.
    /// </summary>
    [ObservableProperty]
    public partial bool IsUnchangedExpanded { get; set; }

    /// <summary>
    /// Gets a value indicating whether the Your value column is shown: some compared field has a user value.
    /// </summary>
    [ObservableProperty]
    public partial bool ShowsUserColumn { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the comparison has something to decide.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNoDifferences))]
    public partial bool HasDifferences { get; private set; }

    /// <summary>
    /// Gets a message shown instead of the comparison, e.g. when the item has no AI result, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? Message { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the runs agree: the view says so and offers the way back.
    /// </summary>
    public bool IsNoDifferences => View is not null && !HasDifferences;

    /// <summary>
    /// Gets a value indicating whether some rows are unchanged.
    /// </summary>
    public bool HasUnchangedRows => UnchangedRows.Count > 0;

    /// <summary>
    /// Gets the unchanged rows' toggle, e.g. "3 fields unchanged".
    /// </summary>
    public string UnchangedText => localizer.Format(UnchangedRows.Count == 1 ? "Compare_Unchanged_One" : "Compare_Unchanged_Other", Format.Number(UnchangedRows.Count));

    /// <summary>
    /// Gets a task for the latest load, for tests.
    /// </summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Shows an item's comparison.
    /// </summary>
    /// <param name="itemId">The item.</param>
    /// <param name="onClose">What closing the comparison does, e.g. bring the browser back.</param>
    /// <returns>A task that completes when the comparison is shown.</returns>
    public Task OpenAsync(Id<MediaItem> itemId, Action onClose)
    {
        ArgumentNullException.ThrowIfNull(onClose);

        close = onClose;
        ItemId = itemId;
        return Loading = LoadAsync(itemId);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
        SetPreview(null);
    }

    /// <summary>
    /// Closes the comparison (Esc, ✕, or the link back when the runs agree).
    /// </summary>
    [RelayCommand]
    private void Close() => close?.Invoke();

    /// <summary>
    /// Expands or collapses the unchanged rows.
    /// </summary>
    [RelayCommand]
    private void ToggleUnchanged() => IsUnchangedExpanded = !IsUnchangedExpanded;

    private async Task LoadAsync(Id<MediaItem> itemId)
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = new CancellationTokenSource();
        var token = loading.Token;
        IsLoading = true;
        Message = null;
        try
        {
            var details = await sender.Send(new GetItemDetailsQuery(itemId), token);
            Title = localizer.Format("Compare_Title", details?.FileName ?? string.Empty);
            var view = await sender.Send(new GetRunComparisonQuery(itemId), token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            Show(view);
            if (details is not null)
            {
                await LoadPreviewAsync(details, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Closed, or another item took over.
        }
        catch (Exception ex)
        {
            LogLoadFailed(logger, ex);
            Message = localizer.Get("Compare_LoadFailed");
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    }

    private void Show(RunComparisonView? view)
    {
        View = view;
        if (view is null)
        {
            Message = localizer.Get("Compare_NoRuns");
            ChangedRows = [];
            UnchangedRows = [];
            HasDifferences = false;
            ShowsUserColumn = false;
            return;
        }

        var comparison = view.Comparison;
        var header = comparison.Runs[0];
        PreviousRunText = header.PreviousRun is { } previous
            ? localizer.Format("Compare_PreviousRun", view.ModelName(previous), RunDate(previous))
            : localizer.Format("Compare_PreviousRun_NotKept", localizer.Get("Compare_NotKept"));
        NewRunText = localizer.Format("Compare_NewRun", view.ModelName(header.NewRun), RunDate(header.NewRun));

        var showsUser = comparison.Fields.Any(field => field.UserValue is not null);
        var rows = comparison.Fields.Select(field => FieldRow(field, view, header, showsUser)).ToList();
        if (TagsRow(comparison, showsUser) is { } tags)
        {
            rows.Add(tags);
        }

        ChangedRows = [.. rows.Where(row => row.IsChanged)];
        UnchangedRows = [.. rows.Where(row => !row.IsChanged)];
        ShowsUserColumn = showsUser;
        HasDifferences = comparison.HasDifferences;
        OnPropertyChanged(nameof(IsNoDifferences));
    }

    private ComparisonRowViewModel FieldRow(FieldComparison field, RunComparisonView view, RunPair header, bool showsUser)
    {
        var label = FieldLabel(field.Field);
        var (previous, next) = field.Previous?.IsList == true || field.New?.IsList == true
            ? ListCells(field)
            : TextCells(field);
        var user = field.UserValue is { } value
            ? ComparisonCell.ForText([new DiffSegment(value.Value.Text, DiffKind.Same)])
            : ComparisonCell.ForPlaceholder(localizer.Get("Compare_None"));
        var isEdited = field.UserValue?.Origin == UserValueOrigin.Edited;
        var isAccepted = field.UserValue?.Origin == UserValueOrigin.Accepted;
        return new ComparisonRowViewModel(label, field.IsChanged, previous, next, user)
        {
            Field = field,
            ShowsUserColumn = showsUser,
            IsEdited = isEdited,
            IsAccepted = isAccepted,
            RunsTip = ReferenceEquals(field.Runs, header) ? null : RunsTip(field.Runs, view),
            AccessibleName = AccessibleName(label, field.IsChanged, previous, next, field.UserValue is null ? null : user.Text, isEdited),
        };
    }

    // Text fields: the previous cell strikes the words the new run removed, the new cell underlines the ones it added.
    private (ComparisonCell Previous, ComparisonCell New) TextCells(FieldComparison field)
    {
        var none = localizer.Get("Compare_None");
        if (!field.IsPreviousKept)
        {
            return (ComparisonCell.ForPlaceholder(localizer.Get("Compare_NotKept")), field.New is { } only ? Plain(only.Text) : ComparisonCell.ForPlaceholder(none));
        }

        if (!field.IsChanged || field.Previous is null || field.New is null)
        {
            var mark = field.IsChanged;
            return (
                field.Previous is { } before ? Marked(before.Text, mark ? DiffKind.Removed : DiffKind.Same) : ComparisonCell.ForPlaceholder(none),
                field.New is { } after ? Marked(after.Text, mark ? DiffKind.Inserted : DiffKind.Same) : ComparisonCell.ForPlaceholder(none));
        }

        var segments = WordDiff.Compare(field.Previous.Text, field.New.Text);
        return (
            ComparisonCell.ForText([.. segments.Where(segment => segment.Kind != DiffKind.Inserted)]),
            ComparisonCell.ForText([.. segments.Where(segment => segment.Kind != DiffKind.Removed)]));

        static ComparisonCell Plain(string text) => Marked(text, DiffKind.Same);

        static ComparisonCell Marked(string text, DiffKind kind) => ComparisonCell.ForText([new DiffSegment(text, kind)]);
    }

    // List fields: chips; the new cell marks "+entry" the new run added, the previous cell "−entry" the ones it dropped.
    private (ComparisonCell Previous, ComparisonCell New) ListCells(FieldComparison field)
    {
        var none = localizer.Get("Compare_None");
        var before = field.Previous?.Items ?? [];
        var after = field.New?.Items ?? [];
        var mark = field.IsPreviousKept && field.IsChanged;
        var previous = !field.IsPreviousKept
            ? ComparisonCell.ForPlaceholder(localizer.Get("Compare_NotKept"))
            : Chips(before, after, DiffKind.Removed);
        return (previous, Chips(after, before, DiffKind.Inserted));

        ComparisonCell Chips(IReadOnlyList<string> entries, IReadOnlyList<string> other, DiffKind kind) => entries.Count == 0
            ? ComparisonCell.ForPlaceholder(none)
            : ComparisonCell.ForChips([.. entries.Select(entry => mark && !other.Contains(entry, StringComparer.OrdinalIgnoreCase)
                ? new ComparisonChip(Signed(entry, kind), kind)
                : new ComparisonChip(entry, DiffKind.Same))]);
    }

    // The tags row: the previous run's tags, then the new run's with "+added" and "−removed" chips (D362, D413).
    private ComparisonRowViewModel? TagsRow(RunComparison comparison, bool showsUser)
    {
        if (comparison.Tags.Count == 0 && comparison.UnchangedTags.Count == 0)
        {
            return null;
        }

        var label = localizer.Get("Details_Tags");
        var unchanged = comparison.UnchangedTags.Select(tag => new ComparisonChip(tag.Value, DiffKind.Same)).ToList();
        var kept = comparison.Runs.Any(pair => pair.PreviousRun is not null);
        var previousChips = unchanged
            .Concat(comparison.Tags.Where(tag => tag.Change == TagChange.Removed).Select(tag => new ComparisonChip(tag.Tag.Value, DiffKind.Same)))
            .ToList();
        var newChips = unchanged
            .Concat(comparison.Tags.Select(tag => new ComparisonChip(Signed(tag.Tag.Value, tag.Change == TagChange.Added ? DiffKind.Inserted : DiffKind.Removed), tag.Change == TagChange.Added ? DiffKind.Inserted : DiffKind.Removed)
            {
                Tag = tag,
                IsNeutral = !tag.IsDecidable,
                Tip = tag.IsDecidable ? null : localizer.Get("Compare_Tag_AlreadyYours"),
            }))
            .ToList();
        var none = localizer.Get("Compare_None");
        var previous = !kept
            ? ComparisonCell.ForPlaceholder(localizer.Get("Compare_NotKept"))
            : previousChips.Count == 0 ? ComparisonCell.ForPlaceholder(none) : ComparisonCell.ForChips(previousChips);
        var next = newChips.Count == 0 ? ComparisonCell.ForPlaceholder(none) : ComparisonCell.ForChips(newChips);
        var isChanged = comparison.Tags.Count > 0;

        // The user's own tags aren't compared here: their changes show as neutral chips with "Already yours".
        var user = ComparisonCell.ForPlaceholder(string.Empty);
        return new ComparisonRowViewModel(label, isChanged, previous, next, user)
        {
            TagChanges = comparison.Tags,
            ShowsUserColumn = showsUser,
            AccessibleName = AccessibleName(label, isChanged, previous, next, null, false),
        };
    }

    private string AccessibleName(string label, bool isChanged, ComparisonCell previous, ComparisonCell next, string? user, bool isEdited)
    {
        var name = localizer.Format(isChanged ? "Compare_Row_NameChanged" : "Compare_Row_Name", label, previous.Text, next.Text);
        return user is null
            ? name
            : name + " " + localizer.Format(isEdited ? "Compare_Row_UserEdited" : "Compare_Row_UserAccepted", user);
    }

    private string RunsTip(RunPair runs, RunComparisonView view)
    {
        var previous = runs.PreviousRun is { } run
            ? localizer.Format("Compare_PreviousRun", view.ModelName(run), RunDate(run))
            : localizer.Format("Compare_PreviousRun_NotKept", localizer.Get("Compare_NotKept"));
        return previous + Environment.NewLine + localizer.Format("Compare_NewRun", view.ModelName(runs.NewRun), RunDate(runs.NewRun));
    }

    private static string RunDate(AnalysisRun run) => Format.Date(run.CompletedAt ?? run.StartedAt);

    private static string Signed(string entry, DiffKind kind) => kind switch
    {
        DiffKind.Inserted => "+" + entry,
        DiffKind.Removed => "−" + entry,
        _ => entry,
    };

    private string FieldLabel(DescriptiveField field) => localizer.Get(field switch
    {
        DescriptiveField.Title => "Details_Title_Label",
        DescriptiveField.Description => "Details_Description",
        _ => "Editor_Field_" + field,
    });

    private async Task LoadPreviewAsync(ItemDetails details, CancellationToken token)
    {
        if (thumbnails is null)
        {
            return;
        }

        try
        {
            var loaded = await thumbnails.LoadAsync(details.Id, details.FileModifiedAt, ThumbnailSize.Large, token).ConfigureAwait(true);
            if (token.IsCancellationRequested || disposed)
            {
                loaded?.Dispose();
                return;
            }

            SetPreview(loaded);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // The preview keeps its placeholder.
        }
    }

    private void SetPreview(ThumbnailLease? newLease)
    {
        var old = lease;
        lease = newLease;
        Preview = newLease?.Bitmap;
        old?.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't load the run comparison")]
    private static partial void LogLoadFailed(ILogger logger, Exception exception);
}
