using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Text;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Ui.Analysis;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Browsing.ItemDetails;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Review.CompareRuns;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Review;

/// <summary>
/// The re-analysis comparison of one item (E08-S06-T01): previous AI run, new AI run and the user value, field by
/// field, with the item's preview. Whoever hosts it (the page that takes the browser's place, later Single review)
/// gives it the item and what closing does. Each changed row is resolved with a radio group and each tag change with
/// ✓ or ✕; Apply writes the decided ones through <see cref="EditMetadataCommand"/> (E08-S06-T02).
/// </summary>
public sealed partial class RunComparisonViewModel : ViewModelBase, IBrowserPage, IDisposable
{
    private readonly ISender sender;
    private readonly Localizer localizer;
    private readonly ThumbnailLoader? thumbnails;
    private readonly ILogger logger;
    private readonly UnsavedChangesGuard? guard;
    private readonly IAnalysisDialogs? dialogs;
    private readonly INotificationService? notifications;
    private readonly HashSet<TagName> settledTags = [];
    private IDisposable? guardRegistration;
    private string fileName = string.Empty;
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
    /// <param name="guard">Asks Save / Discard / Stay when the comparison closes with unapplied choices (D407), or
    /// <see langword="null"/> to close without asking.</param>
    /// <param name="dialogs">Confirms the queue's bulk actions, or <see langword="null"/> to run them without asking.</param>
    /// <param name="notifications">Tells that a bulk action stopped because the page closed, or <see langword="null"/>.</param>
    public RunComparisonViewModel(
        ISender sender,
        Localizer localizer,
        ThumbnailLoader? thumbnails = null,
        ILogger<RunComparisonViewModel>? logger = null,
        UnsavedChangesGuard? guard = null,
        IAnalysisDialogs? dialogs = null,
        INotificationService? notifications = null)
    {
        this.guard = guard;
        this.dialogs = dialogs;
        this.notifications = notifications;
        this.sender = sender;
        this.localizer = localizer;
        this.thumbnails = thumbnails;
        this.logger = logger ?? NullLogger<RunComparisonViewModel>.Instance;
    }

    /// <summary>
    /// Raised when applied choices were written and the comparison shown again, so the view can put the keyboard on
    /// what is left to decide.
    /// </summary>
    public event EventHandler? Applied;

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
    /// Gets a value indicating whether the new results are staged (E08-S06-T03): nothing has changed yet, the rows are
    /// approved or kept, and Apply needs every row decided (DNEW-B2).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AcceptAllText))]
    public partial bool IsStaged { get; private set; }

    /// <summary>
    /// Gets the previous column's header: "Previous AI", or "Current" for staged results.
    /// </summary>
    [ObservableProperty]
    public partial string PreviousColumnText { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the new column's header: "New AI", or "Staged (llava-1.6 · 12/1/2026)" for staged results.
    /// </summary>
    [ObservableProperty]
    public partial string NewColumnText { get; private set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether staged choices are made but some row is still undecided, so Apply waits and the
    /// action bar says why.
    /// </summary>
    [ObservableProperty]
    public partial bool IsStagedIncomplete { get; private set; }

    /// <summary>
    /// Gets the text of the button that picks the new value everywhere: "Accept all new", or "Approve all" when staged.
    /// </summary>
    public string AcceptAllText => localizer.Get(IsStaged ? "Compare_ApproveAll" : "Compare_AcceptAllNew");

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
    [NotifyPropertyChangedFor(nameof(ShowsMessage))]
    public partial string? Message { get; private set; }

    /// <summary>
    /// Gets the number of decided rows and chips.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApplyText), nameof(HasPendingChoices))]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    public partial int DecidedCount { get; private set; }

    /// <summary>
    /// Gets a value indicating whether choices are being applied.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    public partial bool IsApplying { get; private set; }

    /// <summary>
    /// Gets why the last Apply failed, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? ApplyError { get; private set; }

    /// <summary>
    /// Gets a value indicating whether a row or chip is left to decide: the action bar shows.
    /// </summary>
    [ObservableProperty]
    public partial bool HasDecidable { get; private set; }

    /// <summary>
    /// Gets the Apply button's text: "Apply choices", or "Apply 3 choices" with the decided count.
    /// </summary>
    public string ApplyText => DecidedCount switch
    {
        0 => localizer.Get("Compare_Apply"),
        1 => localizer.Format("Compare_Apply_One", Format.Number(1)),
        _ => localizer.Format("Compare_Apply_Other", Format.Number(DecidedCount)),
    };

    /// <summary>
    /// Gets a value indicating whether choices are made and not applied yet.
    /// </summary>
    public bool HasPendingChoices => DecidedCount > 0;

    /// <inheritdoc />
    public bool AsksBeforeLeaving => HasPendingChoices || IsBulkRunning;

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
        settledTags.Clear();
        guardRegistration ??= guard?.Register(new PendingChoices(this));
        return Loading = LoadAsync(itemId);
    }

    /// <summary>
    /// Asks Save / Discard / Stay when choices are made and not applied (D407). While a bulk action runs, it asks
    /// whether to stop it instead, and Stop and leave stops it: the items written already stay written.
    /// </summary>
    /// <returns><see langword="true"/> if the comparison may close.</returns>
    public async Task<bool> ConfirmLeaveAsync()
    {
        if (IsBulkRunning)
        {
            if (dialogs is not null
                && !await dialogs.ConfirmAsync(localizer.Get("Compare_BulkLeave_Confirm"), localizer.Get("Compare_BulkLeave_Button"), localizer.Get("Compare_BulkLeave_Stay")))
            {
                return false;
            }

            StopBulk();
            return true;
        }

        return !HasPendingChoices || guard is null || await guard.ConfirmLeaveAsync(new PendingChoices(this));
    }

    /// <summary>
    /// Applies the decided rows and chips, then shows the comparison again: the resolved ones have nothing left to
    /// decide, and undecided ones keep their suggestions.
    /// </summary>
    /// <returns><see langword="true"/> if the choices were written.</returns>
    public Task<bool> ApplyChoicesAsync() => ApplyCoreAsync(closeWhenDone: false);

    /// <inheritdoc />
    public void Deactivate() => Dispose();

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        guardRegistration?.Dispose();
        guardRegistration = null;
        if (bulk is not null)
        {
            // The page closed under a running bulk action, e.g. another library opened: say so rather than stop quietly.
            notifications?.Warning(localizer.Get("Compare_BulkStoppedOnLeave"));
        }

        bulk?.Cancel();
        bulk?.Dispose();
        Watch([]);
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
        SetPreview(null);
    }

    /// <summary>
    /// Closes the comparison (Esc, ✕, or the link back when the runs agree).
    /// </summary>
    [RelayCommand]
    private async Task CloseAsync()
    {
        if (await ConfirmLeaveAsync())
        {
            close?.Invoke();
        }
    }

    /// <summary>
    /// Picks Accept new on every row that offers it and ✓ on every decidable chip. Nothing is applied yet.
    /// </summary>
    [RelayCommand]
    private void AcceptAllNew()
    {
        foreach (var row in ChangedRows)
        {
            row.Choose(FieldResolution.AcceptNew);
            foreach (var chip in row.DecidableChips)
            {
                chip.Decision = true;
            }
        }
    }

    /// <summary>
    /// Picks Keep current on every row that offers it and ✕ on every decidable chip; a row without a user value stays
    /// undecided. Nothing is applied yet.
    /// </summary>
    [RelayCommand]
    private void KeepAllCurrent()
    {
        foreach (var row in ChangedRows)
        {
            row.Choose(FieldResolution.KeepCurrent);
            foreach (var chip in row.DecidableChips)
            {
                chip.Decision = false;
            }
        }
    }

    /// <summary>
    /// Applies the choices; when nothing is left to decide, the comparison closes, or in the New suggestions queue moves
    /// on to the next item.
    /// </summary>
    /// <returns>A task that completes when the choices are applied.</returns>
    [RelayCommand(CanExecute = nameof(CanApply))]
    private Task ApplyAsync() => ApplyCoreAsync(closeWhenDone: true);

    private bool CanApply() => DecidedCount > 0 && !IsApplying && !IsStagedIncomplete;

    private List<FieldChoice> FieldChoices() => [.. ChangedRows
        .Where(row => row.Field is not null && row.Choice is not null)
        .Select(row => new FieldChoice(row.Field!.Field, row.Choice!.Value))];

    private List<ComparisonChip> DecidedChips() => [.. ChangedRows.SelectMany(row => row.DecidableChips).Where(chip => chip.Decision is not null)];

    private async Task<bool> ApplyCoreAsync(bool closeWhenDone)
    {
        if (View is not { } view || ItemId is not { } id || IsApplying)
        {
            return false;
        }

        var fields = FieldChoices();
        var chips = DecidedChips();
        if (fields.Count == 0 && chips.Count == 0)
        {
            return true;
        }

        if (IsStagedIncomplete)
        {
            ApplyError = localizer.Get("Compare_StagedIncomplete");
            return false;
        }

        var wasStaged = IsStaged;
        IsApplying = true;
        ApplyError = null;
        try
        {
            var edits = ComparisonChoices.ToEdits(
                view.Comparison,
                fields,
                chips.Select(chip => new TagChoice(chip.Tag!.Tag, chip.Decision!.Value)),
                view.RetainedPreviousRuns);
            if (edits.Count > 0)
            {
                var result = await sender.Send(new EditMetadataCommand([id], edits));
                if (result.Error is { } error)
                {
                    ApplyError = localizer.Format("Editor_Error_" + error.Code, error.Limit ?? 0, error.Tag ?? string.Empty);
                    return false;
                }
            }

            // ✓ on a tag the new run dropped and the user doesn't have writes nothing: the tag is gone already. It
            // stays settled while the comparison is open, so it isn't asked again.
            foreach (var chip in chips.Where(chip => chip.Decision == true && chip.Tag!.Change == TagChange.Removed && chip.Tag.UserOrigin is null))
            {
                settledTags.Add(chip.Tag!.Tag);
            }

            // Staged results are settled in one go: once approved or discarded, what is left is an ordinary comparison
            // of runs the user just decided on, so the comparison closes.
            Show(await sender.Send(new GetRunComparisonQuery(id)));
            if (closeWhenDone && (!HasDecidable || (wasStaged && !IsStaged)))
            {
                if (IsQueue)
                {
                    await AdvanceAsync();
                }
                else
                {
                    close?.Invoke();
                }
            }
            else
            {
                Applied?.Invoke(this, EventArgs.Empty);
            }

            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogApplyFailed(logger, ex);
            ApplyError = localizer.Get("Compare_ApplyFailed");
            return false;
        }
        finally
        {
            IsApplying = false;
        }
    }

    private void DiscardChoices()
    {
        foreach (var row in ChangedRows)
        {
            row.Choice = null;
            foreach (var chip in row.DecidableChips)
            {
                chip.Decision = null;
            }
        }
    }

    // Counts the decided rows and chips whenever a choice changes.
    private void Watch(IReadOnlyList<ComparisonRowViewModel> rows)
    {
        foreach (var row in ChangedRows)
        {
            row.PropertyChanged -= OnChoiceChanged;
            foreach (var chip in row.DecidableChips)
            {
                chip.PropertyChanged -= OnChoiceChanged;
            }
        }

        foreach (var row in rows)
        {
            row.PropertyChanged += OnChoiceChanged;
            foreach (var chip in row.DecidableChips)
            {
                chip.PropertyChanged += OnChoiceChanged;
            }
        }
    }

    private void OnChoiceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ComparisonRowViewModel.Choice) or nameof(ComparisonChip.Decision))
        {
            Count();
        }
    }

    private void Count()
    {
        var fields = FieldChoices();
        var chips = DecidedChips();
        IsStagedIncomplete = View?.Comparison is { IsStaged: true } comparison
            && fields.Count + chips.Count > 0
            && !ComparisonChoices.IsComplete(comparison, fields, chips.Select(chip => new TagChoice(chip.Tag!.Tag, chip.Decision!.Value)));
        DecidedCount = fields.Count + chips.Count;
        ApplyCommand.NotifyCanExecuteChanged();
    }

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
        IsQueueEmpty = false;
        Message = null;
        try
        {
            var details = await sender.Send(new GetItemDetailsQuery(itemId), token);
            fileName = details?.FileName ?? string.Empty;
            Title = localizer.Format("Compare_Title", fileName);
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
            IsStaged = false;
            Watch([]);
            ChangedRows = [];
            HasDecidable = false;
            DecidedCount = 0;
            UnchangedRows = [];
            HasDifferences = false;
            ShowsUserColumn = false;
            return;
        }

        var comparison = view.Comparison;
        var header = comparison.Runs.FirstOrDefault(pair => pair.IsStaged) ?? comparison.Runs[0];
        IsStaged = comparison.IsStaged;
        PreviousRunText = header.PreviousRun is { } previous
            ? localizer.Format("Compare_PreviousRun", view.ModelName(previous), RunDate(previous))
            : localizer.Format("Compare_PreviousRun_NotKept", localizer.Get("Compare_NotKept"));
        NewRunText = localizer.Format("Compare_NewRun", view.ModelName(header.NewRun), RunDate(header.NewRun));
        PreviousColumnText = localizer.Get(IsStaged ? "Compare_Column_Current" : "Compare_Column_Previous");
        NewColumnText = IsStaged
            ? localizer.Format("Compare_Column_Staged", view.ModelName(header.NewRun), RunDate(header.NewRun))
            : localizer.Get("Compare_Column_New");

        var showsUser = comparison.Fields.Any(field => field.UserValue is not null);
        var rows = comparison.Fields.Select(field => FieldRow(field, view, header, showsUser)).ToList();
        if (TagsRow(comparison, showsUser) is { } tags)
        {
            rows.Add(tags);
        }

        var changed = rows.Where(row => row.IsChanged).ToList();
        Watch(changed);
        ChangedRows = changed;
        UnchangedRows = [.. rows.Where(row => !row.IsChanged)];
        ShowsUserColumn = showsUser;
        HasDifferences = comparison.HasDifferences;
        HasDecidable = changed.Any(row => row.IsDecidable || row.DecidableChips.Any());
        ApplyError = null;
        Count();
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

        // A changed field needs a decision while it has no user value, or its user value has a suggestion. Once
        // resolved it has a user value from a run and no suggestion, though the two runs still differ. A staged row
        // always needs one: approving or keeping is what settles the staged run (DNEW-B2).
        var staged = field.Runs.IsStaged;
        var resolutions = field.IsChanged && (staged || field.UserValue is null || field.HasSuggestion) ? field.Resolutions : [];
        var row = new ComparisonRowViewModel(label, field.IsChanged, previous, next, user)
        {
            Field = field,
            ShowsUserColumn = showsUser,
            IsEdited = isEdited,
            IsAccepted = isAccepted,
            PreviousHeader = PreviousColumnText,
            NewHeader = NewColumnText,
            RunsTip = Equals(field.Runs, header) ? null : RunsTip(field.Runs, view),
            AccessibleName = AccessibleName(label, field.IsChanged, previous, next, field.UserValue is null ? null : user.Text, isEdited),
            ShowsKeepNote = resolutions.Count > 0 && field.UserValue is not null && !resolutions.Contains(FieldResolution.RestorePrevious),
            KeepNote = localizer.Get(staged ? "Compare_KeepNote_Staged" : "Compare_KeepNote"),
        };
        row.Offer([.. resolutions.Select(resolution =>
        {
            // A staged run's new value is approved rather than accepted.
            var key = staged && resolution == FieldResolution.AcceptNew ? "Compare_Approve" : "Compare_" + resolution;
            return new ResolutionOptionViewModel(row, resolution, localizer.Get(key), localizer.Format(key + "_For", label));
        })]);
        return row;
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
            .Concat(comparison.Tags.Select(TagChip))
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
            PreviousHeader = PreviousColumnText,
            NewHeader = NewColumnText,
            AccessibleName = AccessibleName(label, isChanged, previous, next, null, false),
        };
    }

    private ComparisonChip TagChip(TagComparison tag)
    {
        var added = tag.Change == TagChange.Added;
        var kind = added ? DiffKind.Inserted : DiffKind.Removed;
        var settled = settledTags.Contains(tag.Tag);
        var name = tag.Tag.Value;
        return new ComparisonChip(Signed(name, kind), kind)
        {
            Tag = tag,
            IsNeutral = !tag.IsDecidable || settled,
            Tip = settled ? localizer.Get("Compare_Tag_Settled") : tag.IsDecidable ? null : localizer.Get("Compare_Tag_AlreadyYours"),
            AcceptLabel = localizer.Get(added ? "Compare_Tag_Add" : "Compare_Tag_Remove"),
            DismissLabel = localizer.Get(added ? "Compare_Tag_Dismiss" : "Compare_Tag_Keep"),
            AcceptName = localizer.Format(added ? "Compare_Tag_AddName" : "Compare_Tag_RemoveName", name),
            DismissName = localizer.Format(added ? "Compare_Tag_DismissName" : "Compare_Tag_KeepName", name),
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't apply the comparison's choices")]
    private static partial void LogApplyFailed(ILogger logger, Exception exception);

    /// <summary>
    /// Lets the <see cref="UnsavedChangesGuard"/> apply or drop the choices made and not applied (D407).
    /// </summary>
    /// <param name="comparison">The comparison.</param>
    private sealed class PendingChoices(RunComparisonViewModel comparison) : IStagedEditor
    {
        public bool HasUnsavedChanges => !comparison.disposed && comparison.HasPendingChoices;

        public string Description => comparison.localizer.Format("Compare_GuardName", comparison.fileName);

        public Task<bool> SaveAsync() => comparison.ApplyChoicesAsync();

        public void Discard() => comparison.DiscardChoices();
    }
}
