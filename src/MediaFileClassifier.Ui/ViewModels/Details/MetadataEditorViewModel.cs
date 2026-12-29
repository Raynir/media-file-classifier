using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.UseCases.Analysis.GetDescriberFields;
using MediaFileClassifier.UseCases.Metadata;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Metadata.GetItemMetadata;
using MediaFileClassifier.UseCases.Metadata.SuggestTags;
using MediaFileClassifier.UseCases.Tags;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Details;

/// <summary>
/// The metadata editor in the details panel (E07-S02): the focused item's descriptive and AI fields and its tags, as a
/// working copy that changes only when the user saves (D019).
/// </summary>
public sealed partial class MetadataEditorViewModel : ViewModelBase
{
    private const int SuggestionLimit = 8;

    private readonly ISender sender;
    private readonly Localizer localizer;
    private readonly ILogger logger;
    private readonly ProvenanceText provenances;
    private int loads;
    private int suggestionRequests;
    private ItemMetadataView? shown;
    private int hintRequests;

    /// <summary>
    /// Initializes a new instance of the <see cref="MetadataEditorViewModel"/> class.
    /// </summary>
    /// <param name="sender">Sends the use cases.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="logger">Logs a load that failed.</param>
    public MetadataEditorViewModel(ISender sender, Localizer localizer, ILogger? logger = null)
    {
        this.sender = sender;
        this.localizer = localizer;
        this.logger = logger ?? NullLogger.Instance;
        provenances = new ProvenanceText(localizer);
        Descriptive =
        [
            Create(DescriptiveField.Title, "Details_Title_Label"),
            Create(DescriptiveField.Description, "Details_Description"),
            Create(DescriptiveField.Summary, "Editor_Field_Summary"),
            Create(DescriptiveField.Notes, "Editor_Field_Notes"),
        ];
        Analysis =
        [
            Create(DescriptiveField.Objects, "Editor_Field_Objects"),
            Create(DescriptiveField.Scenes, "Editor_Field_Scenes"),
            Create(DescriptiveField.Actions, "Editor_Field_Actions"),
            Create(DescriptiveField.Emotions, "Editor_Field_Emotions"),
            Create(DescriptiveField.OcrText, "Editor_Field_OcrText"),
        ];
        Transcript = Create(DescriptiveField.Transcript, "Editor_Field_Transcript", isReadOnly: true);
        CustomFields = new CustomFieldsSectionViewModel(sender, localizer, this.logger);
        CustomFields.Changed += (_, _) => UpdateDirty();
        localizer.Changed += (_, _) => RefreshLabels();
    }

    /// <summary>
    /// Gets the title, description, summary and notes.
    /// </summary>
    public IReadOnlyList<EditableFieldViewModel> Descriptive { get; }

    /// <summary>
    /// Raised after a save was written and the editor reloaded, e.g. for Single review to move to the next item.
    /// </summary>
    public event EventHandler? Saved;

    /// <summary>
    /// Gets or sets the review outcome a save marks the item with, or <see langword="null"/> outside review (D666).
    /// </summary>
    public ReviewOutcome? SaveReview { get; set; }

    /// <summary>
    /// Gets the AI analysis fields: objects, scenes, actions, emotions and OCR text.
    /// </summary>
    public IReadOnlyList<EditableFieldViewModel> Analysis { get; }

    /// <summary>
    /// Gets the transcript, shown read-only when the item has one.
    /// </summary>
    public EditableFieldViewModel Transcript { get; }

    /// <summary>
    /// Gets the item's tags.
    /// </summary>
    public ObservableCollection<TagChipViewModel> Tags { get; } = [];

    /// <summary>
    /// Gets the item being edited, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial Id<MediaItem>? ItemId { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the item has tags.
    /// </summary>
    [ObservableProperty]
    public partial bool HasTags { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the item has a transcript.
    /// </summary>
    [ObservableProperty]
    public partial bool HasTranscript { get; private set; }

    /// <summary>
    /// Gets a value indicating whether an analyzer of the item kept a previous run, so its runs can be compared (E08-S06).
    /// </summary>
    [ObservableProperty]
    public partial bool HasPreviousRun { get; private set; }

    /// <summary>
    /// Gets a value indicating whether anything is staged and not saved.
    /// </summary>
    [ObservableProperty]
    public partial bool IsDirty { get; private set; }

    /// <summary>
    /// Gets a value indicating whether a save is running.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsSaving { get; private set; }

    /// <summary>
    /// Gets a message about a save that failed for a reason other than a field's value, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? SaveError { get; private set; }

    /// <summary>
    /// Gets or sets a notice about the staged changes, shown in the Save bar, or <see langword="null"/>: the item is held
    /// after the selection moved away (E07-S12-T01), or changed in the background (E07-S12-T02).
    /// </summary>
    [ObservableProperty]
    public partial string? Notice { get; internal set; }

    /// <summary>
    /// Gets the hint about the tag just typed, when the library's tag rules merged or renamed it.
    /// </summary>
    [ObservableProperty]
    public partial TagHintViewModel? Hint { get; private set; }

    /// <summary>
    /// Gets the lookup of the hint for the last typed tag, for tests.
    /// </summary>
    public Task HintLoading { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Gets or sets the text typed into the tag input.
    /// </summary>
    [ObservableProperty]
    public partial string NewTagText { get; set; } = string.Empty;

    /// <summary>
    /// Gets the tags offered for the typed text, most used first.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Suggestions { get; private set; } = [];

    /// <summary>
    /// Gets a message about a tag the service refused, shown under the tag input, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? TagError { get; private set; }

    /// <summary>
    /// Gets a task for the latest load, for tests.
    /// </summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Gets a task for the latest suggestion lookup, for tests.
    /// </summary>
    internal Task SuggestionsLoading { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Gets the "My fields" section: the library's custom fields (E07-S06).
    /// </summary>
    public CustomFieldsSectionViewModel CustomFields { get; }

    private IEnumerable<EditableFieldViewModel> AllFields => [.. Descriptive, .. Analysis];

    /// <summary>
    /// Shows an item's metadata. The staged changes of the item shown before are dropped.
    /// </summary>
    /// <param name="itemId">The item, or <see langword="null"/> for none.</param>
    /// <returns>A task that completes when the fields are filled.</returns>
    public Task LoadAsync(Id<MediaItem>? itemId) => Loading = LoadCoreAsync(itemId);

    /// <summary>
    /// Drops every staged change.
    /// </summary>
    [RelayCommand]
    public void Cancel()
    {
        foreach (var field in AllFields)
        {
            field.Discard();
        }

        CustomFields.Discard();
        ApplyTags(shown);
        NewTagText = string.Empty;
        TagError = null;
        ClearHint();
        SaveError = null;
        Notice = null;
        UpdateDirty();
    }

    /// <summary>
    /// Stages a tag the user typed: it is added when the user saves. A tag the item shows already is left as it is,
    /// unless a removal or rejection of it is staged, which is undone. Tags compare ignoring case.
    /// </summary>
    /// <param name="text">The tag as typed.</param>
    /// <returns><see langword="true"/> if the text was taken, <see langword="false"/> if it is empty.</returns>
    public bool AddTag(string? text)
    {
        var clean = TagNormalizer.CleanUserTag(text);
        if (clean.Length == 0)
        {
            return false;
        }

        TagError = null;
        ClearHint();
        var existing = Tags.FirstOrDefault(chip => string.Equals(chip.Text, clean, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            var added = new TagChipViewModel(clean, MetadataSource.User, stage: TagStage.Added);
            AddChip(added);
            UpdateDirty();
            HintLoading = LoadHintAsync(added);
        }
        else if (existing.Stage is TagStage.Removed or TagStage.Rejected)
        {
            existing.Stage = TagStage.Unchanged;
        }

        return true;
    }

    /// <summary>
    /// Takes the text in the tag input as a tag and clears the input.
    /// </summary>
    [RelayCommand]
    public void AddTypedTag()
    {
        if (AddTag(NewTagText))
        {
            NewTagText = string.Empty;
        }
    }

    /// <summary>
    /// Stages the removal of a tag the user has. A tag typed and not saved is dropped.
    /// </summary>
    /// <param name="chip">The tag.</param>
    [RelayCommand]
    public void RemoveTag(TagChipViewModel? chip) => Stage(chip, TagStage.Removed, chip?.CanRemove == true);

    /// <summary>
    /// Stages the rejection of a tag, so AI runs and the file don't add it again. A tag typed and not saved is dropped.
    /// </summary>
    /// <param name="chip">The tag.</param>
    [RelayCommand]
    public void RejectTag(TagChipViewModel? chip) => Stage(chip, TagStage.Rejected, chip?.CanReject == true);

    /// <summary>
    /// Stages following a tag's new AI suggestion: an added tag is confirmed as the user's, a tag the AI dropped is
    /// removed. Saving stores it (D020).
    /// </summary>
    /// <param name="chip">The tag.</param>
    [RelayCommand]
    public void AcceptTagSuggestion(TagChipViewModel? chip) => StageSuggestion(chip, SuggestionStage.Accepted);

    /// <summary>
    /// Stages keeping a tag as it is and clearing its new AI suggestion.
    /// </summary>
    /// <param name="chip">The tag.</param>
    [RelayCommand]
    public void DismissTagSuggestion(TagChipViewModel? chip) => StageSuggestion(chip, SuggestionStage.Dismissed);

    /// <summary>
    /// Takes back the removal or rejection staged on a tag, or the accept or dismiss staged on its suggestion.
    /// </summary>
    /// <param name="chip">The tag.</param>
    [RelayCommand]
    public void UndoTagSuggestion(TagChipViewModel? chip) => StageSuggestion(chip, SuggestionStage.None);

    /// <summary>
    /// Takes back the removal or rejection staged on a tag.
    /// </summary>
    /// <param name="chip">The tag.</param>
    [RelayCommand]
    public void UndoTag(TagChipViewModel? chip) => Stage(chip, TagStage.Unchanged, chip is { Stage: TagStage.Removed or TagStage.Rejected });

    /// <summary>
    /// Saves every staged change to the item as one edit (D019). A value the service refuses is shown next to its
    /// field, nothing is written, and the staged changes stay.
    /// </summary>
    /// <returns>A task that completes when the save has finished.</returns>
    [RelayCommand(CanExecute = nameof(CanSave))]
    public async Task SaveAsync()
    {
        var saved = false;
        if (ItemId is not { } id || CustomFields.HasError)
        {
            return;
        }

        var edits = BuildEdits();
        if (edits.Count == 0)
        {
            return;
        }

        IsSaving = true;
        SaveError = null;
        try
        {
            var result = await sender.Send(new EditMetadataCommand([id], edits, Review: SaveReview));
            if (result.Error is { } error)
            {
                ShowError(error);
                return;
            }

            saved = true;

            // The saved values come back from the library, so the editor shows what is stored.
            if (ItemId == id)
            {
                await LoadCoreAsync(id);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogSaveFailed(logger, ex);
            SaveError = localizer.Get("Editor_Error_SaveFailed");
        }
        finally
        {
            IsSaving = false;
        }

        // Not for an item the editor has moved on from while the save ran.
        if (saved && ItemId == id)
        {
            Saved?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Lists the edits that make the item what the editor shows: nothing for a field that didn't change.
    /// </summary>
    /// <returns>The edits, in the order the service applies them.</returns>
    internal List<MetadataEdit> BuildEdits() =>
        [.. BuildEdits(AllFields.Where(field => field.IsDirty), includeTags: true), .. CustomFields.BuildEdits()];

    private List<MetadataEdit> BuildEdits(IEnumerable<EditableFieldViewModel> fields, bool includeTags)
    {
        var edits = new List<MetadataEdit>();
        foreach (var field in fields)
        {
            edits.Add(field switch
            {
                { IsReverted: true } => new MetadataEdit.RevertField(field.Field),
                { IsConfirmed: true } => new MetadataEdit.ConfirmField(field.Field),
                { SuggestionStaged: SuggestionStage.Accepted } => new MetadataEdit.AcceptFieldSuggestion(field.Field),
                { SuggestionStaged: SuggestionStage.Dismissed } => new MetadataEdit.DismissFieldSuggestion(field.Field),
                _ => new MetadataEdit.SetField(field.Field, field.ToValue()),
            });
        }

        if (!includeTags)
        {
            return edits;
        }

        // A tag's suggestion is dealt with only while nothing else is staged on the tag, which clears it anyway.
        edits.AddRange(Tags.Where(chip => chip.Stage == TagStage.Unchanged && chip.SuggestionStaged == SuggestionStage.Accepted)
            .Select(chip => (MetadataEdit)new MetadataEdit.AcceptTagSuggestion(TagName.From(chip.Text))));
        edits.AddRange(Tags.Where(chip => chip.Stage == TagStage.Unchanged && chip.SuggestionStaged == SuggestionStage.Dismissed)
            .Select(chip => (MetadataEdit)new MetadataEdit.DismissTagSuggestion(TagName.From(chip.Text))));

        // Removals and rejections go first, so a tag staged for removal and typed again nets out in the service.
        edits.AddRange(Tags.Where(chip => chip.Stage == TagStage.Removed).Select(chip => (MetadataEdit)new MetadataEdit.RemoveTag(TagName.From(chip.Text))));
        edits.AddRange(Tags.Where(chip => chip.Stage == TagStage.Rejected).Select(chip => (MetadataEdit)new MetadataEdit.RejectTag(TagName.From(chip.Text))));
        edits.AddRange(Tags.Where(chip => chip.Stage == TagStage.Added).Select(chip => (MetadataEdit)new MetadataEdit.AddTag(chip.Text)));
        return edits;
    }

    partial void OnNewTagTextChanged(string value)
    {
        TagError = null;
        if (value.Length > 0)
        {
            ClearHint();
        }

        SuggestionsLoading = LoadSuggestionsAsync(value);
    }

    private void StageSuggestion(TagChipViewModel? chip, SuggestionStage stage)
    {
        if (chip is null || chip.Suggestion is null || (stage != SuggestionStage.None && !chip.CanDecideSuggestion))
        {
            return;
        }

        chip.SuggestionStaged = stage;
        UpdateDirty();
    }

    private void Stage(TagChipViewModel? chip, TagStage stage, bool allowed)
    {
        if (chip is null || !allowed)
        {
            return;
        }

        if (chip.Stage == TagStage.Added && stage != TagStage.Unchanged)
        {
            // A tag that was never saved has nothing to remove or reject.
            Tags.Remove(chip);
            chip.PropertyChanged -= OnChipChanged;
        }
        else
        {
            chip.Stage = stage;
        }

        HasTags = Tags.Count > 0;
        UpdateDirty();
    }

    private void AddChip(TagChipViewModel chip)
    {
        chip.PropertyChanged += OnChipChanged;
        Tags.Add(chip);
        HasTags = true;
    }

    private void OnChipChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TagChipViewModel.Stage) or nameof(TagChipViewModel.SuggestionStaged))
        {
            UpdateDirty();
        }
    }

    private async Task LoadSuggestionsAsync(string text)
    {
        var request = ++suggestionRequests;
        IReadOnlyList<TagSuggestionItem> found;
        try
        {
            found = await sender.Send(new SuggestTagsQuery(text, SuggestionLimit + Tags.Count));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogSuggestFailed(logger, ex);
            found = [];
        }

        if (request != suggestionRequests)
        {
            return;
        }

        var shownTags = Tags.Where(chip => chip.Stage is not (TagStage.Removed or TagStage.Rejected)).Select(chip => chip.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Suggestions = [.. found.Select(tag => tag.Text).Where(tag => !shownTags.Contains(tag)).Take(SuggestionLimit)];
    }

    private bool CanSave() => IsDirty && !IsSaving && !CustomFields.HasError;

    private void ShowError(MetadataValidationError error)
    {
        var field = AllFields.FirstOrDefault(candidate => candidate.Field == error.Field);
        var message = localizer.Format("Editor_Error_" + error.Code, error.Limit ?? 0, error.Tag ?? string.Empty);
        if (error.Code is MetadataValidationCode.TagEmpty or MetadataValidationCode.TagTooLong or MetadataValidationCode.TagInvalidCharacter or MetadataValidationCode.TooManyTags)
        {
            TagError = message;
        }
        else if (field is null)
        {
            SaveError = message;
        }
        else
        {
            field.Error = message;
        }
    }

    private EditableFieldViewModel Create(DescriptiveField field, string labelKey, bool isReadOnly = false)
    {
        var item = new EditableFieldViewModel(field, labelKey, localizer.Get(labelKey), isReadOnly) { Provenances = provenances };
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EditableFieldViewModel.IsDirty))
            {
                UpdateDirty();
            }
        };
        return item;
    }

    private void RefreshLabels()
    {
        Hint?.Refresh();
        foreach (var field in AllFields.Append(Transcript))
        {
            field.Label = localizer.Get(field.LabelKey);
        }
    }

    private void UpdateDirty()
    {
        if (Hint is { } hint && !Tags.Any(chip => chip.Stage == TagStage.Added && string.Equals(chip.Text, hint.Typed, StringComparison.OrdinalIgnoreCase)))
        {
            ClearHint();
        }

        IsDirty = AllFields.Any(field => field.IsDirty) || Tags.Any(chip => chip.IsStaged) || CustomFields.IsDirty;
        if (!IsDirty)
        {
            // A notice is about staged changes.
            Notice = null;
        }

        SaveCommand.NotifyCanExecuteChanged();
    }

    private async Task LoadCoreAsync(Id<MediaItem>? itemId)
    {
        var load = ++loads;
        ItemId = itemId;
        ItemMetadataView? view = null;
        if (itemId is { } id)
        {
            try
            {
                view = await sender.Send(new GetItemMetadataQuery(id));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogLoadFailed(logger, ex);
            }
        }

        var producible = itemId is null ? null : await GetProducibleFieldsAsync();
        var definitions = itemId is null ? [] : await CustomFields.GetDefinitionsAsync();
        if (load != loads)
        {
            return;
        }

        provenances.Producible = producible;
        Apply(view, definitions);
    }

    private async Task<DescriberFields?> GetProducibleFieldsAsync()
    {
        try
        {
            return await sender.Send(new GetDescriberFieldsQuery());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogLoadFailed(logger, ex);
            return null;
        }
    }

    private void Apply(ItemMetadataView? view, IReadOnlyList<CustomFieldDefinition>? definitions)
    {
        provenances.ModelNames = view?.ModelNames ?? provenances.ModelNames;
        provenances.ConfidenceThreshold = view?.ConfidenceThreshold ?? provenances.ConfidenceThreshold;
        foreach (var field in AllFields.Append(Transcript))
        {
            field.Load(view is null ? new FieldMetadataView(field.Field, null, null, null, null, null) : view[field.Field]);
        }

        HasTranscript = Transcript.HasText;
        shown = view;
        HasPreviousRun = view?.HasPreviousRun == true;
        CustomFields.Load(definitions, view?.CustomValues);
        ApplyTags(view);
        NewTagText = string.Empty;
        TagError = null;
        ClearHint();
        Notice = null;
        UpdateDirty();
    }

    private void ApplyTags(ItemMetadataView? view)
    {
        foreach (var chip in Tags)
        {
            chip.PropertyChanged -= OnChipChanged;
        }

        Tags.Clear();
        foreach (var tag in view?.Tags ?? [])
        {
            var level = tag.Tag.Source == MetadataSource.AI ? ConfidenceLevels.Of(tag.Tag.Confidence, provenances.ConfidenceThreshold) : ConfidenceLevel.None;
            AddChip(new TagChipViewModel(tag.Tag.Tag.Value, tag.Tag.Source, tag.Tag.Confidence, suggestion: tag.Suggestion)
            {
                ConfidenceLevel = level,
                ConfidenceTip = level != ConfidenceLevel.None && tag.Tag.Confidence is { } score ? provenances.ConfidenceTip(score, tag.Tag.ModelId) : string.Empty,
            });
        }

        HasTags = Tags.Count > 0;
    }

    private void ClearHint()
    {
        hintRequests++;
        Hint = null;
    }

    private async Task LoadHintAsync(TagChipViewModel chip)
    {
        var request = hintRequests;
        (string Target, bool Renamed)? found;
        try
        {
            found = await TagHintViewModel.FindAsync(sender, chip.Text);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogHintFailed(logger, ex);
            return;
        }

        if (request == hintRequests && found is { } ruled && Tags.Contains(chip) && chip.Stage == TagStage.Added)
        {
            Hint = new TagHintViewModel(localizer, chip.Text, ruled.Target, ruled.Renamed, UseHinted, ClearHint);
        }
    }

    private void UseHinted(TagHintViewModel hint)
    {
        var typed = Tags.FirstOrDefault(chip => string.Equals(chip.Text, hint.Typed, StringComparison.OrdinalIgnoreCase));
        if (typed is not null)
        {
            RemoveTag(typed);
        }

        AddTag(hint.Target);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't check the typed tag against the tag rules")]
    private static partial void LogHintFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't save the metadata edits")]
    private static partial void LogSaveFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't look up tags to suggest")]
    private static partial void LogSuggestFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't load the metadata to edit")]
    private static partial void LogLoadFailed(ILogger logger, Exception exception);
}
