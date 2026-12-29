using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Activity.RecordActivity;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Metadata.UndoBulkEdit;
using MediaFileClassifier.UseCases.Review.UndoReviewAction;
using MediatR;

namespace MediaFileClassifier.UseCases.Metadata.EditMetadata;

/// <summary>
/// Applies a list of edits to one or more items (E07-S01-T02): the editor's Save, a review action or a bulk edit.
/// All edits of an item are applied in order in one transaction, with the item's keyword index row, so the item is
/// never half saved and the change is searchable on the next query. The edits are checked first (<see cref="MetadataValidator"/>,
/// <see cref="MetadataLimits"/>); if one is refused, nothing is written. Many items are written in batches. One
/// <see cref="ItemsMetadataChanged"/> is published with every changed item, also when a later batch fails.
/// </summary>
/// <param name="ItemIds">The items. Items that don't exist are skipped.</param>
/// <param name="Edits">The edits, applied in order.</param>
/// <param name="CaptureUndo">Whether to keep what each changed item looked like before, for <see cref="UndoBulkEditCommand"/>
/// (E07-S03-T03). It replaces the earlier undo; a cancelled or failed edit keeps what it wrote.</param>
/// <param name="Progress">Receives the number of items handled so far, after each item. Called on the writer's thread.</param>
/// <param name="Review">The review outcome of a review action (E08-S03, D021), written with the edits in the same
/// transaction (<see cref="Infrastructure.Abstractions.Repositories.IMediaItemRepository.ReviewAsync"/>): Accepted for
/// Accept, Rejected for Reject, Edited for a save from the editor in review mode. <see langword="null"/> (an edit outside
/// review) leaves the review state alone. With an outcome, every existing item is reviewed, also when the edits change
/// nothing.</param>
/// <param name="Operation">The entry of the edit history, or <see langword="null"/> for an edit or, with an outcome, a
/// review.</param>
public sealed record EditMetadataCommand(
    IReadOnlyCollection<Id<MediaItem>> ItemIds,
    IReadOnlyList<MetadataEdit> Edits,
    bool CaptureUndo = false,
    IProgress<int>? Progress = null,
    ReviewOutcome? Review = null,
    MetadataOperation? Operation = null)
    : IRequest<EditMetadataResult>;

/// <summary>
/// The outcome of <see cref="EditMetadataCommand"/>.
/// </summary>
/// <param name="ChangedItemIds">The items the edits changed.</param>
/// <param name="Error">Why the edits were refused, or <see langword="null"/> if they were applied. Nothing is written
/// when there is an error.</param>
public sealed record EditMetadataResult(IReadOnlyList<Id<MediaItem>> ChangedItemIds, MetadataValidationError? Error = null)
{
    /// <summary>
    /// Gets the items a review action reviewed (<see cref="EditMetadataCommand.Review"/>), whether or not their metadata
    /// changed; empty for an edit outside review.
    /// </summary>
    public IReadOnlyList<Id<MediaItem>> ReviewedItemIds { get; init; } = [];

    /// <summary>
    /// Gets the changed RAW files hidden behind a picture (MFC-675), also those <see cref="ChangedItemIds"/> leaves out
    /// because their picture counts for them.
    /// </summary>
    public IReadOnlyList<Id<MediaItem>> HiddenItemIds { get; init; } = [];
}

/// <summary>
/// Handles <see cref="EditMetadataCommand"/> for the open library.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="clock">The clock, for the change time.</param>
/// <param name="publisher">Publishes the change.</param>
/// <param name="undoStore">Keeps what a bulk edit changed, for Undo.</param>
/// <param name="sender">Records the event in the activity log, or <see langword="null"/> for none.</param>
/// <param name="reviewUndo">Keeps review actions for their undo (E08-S03-T04), or <see langword="null"/> for none.</param>
/// <param name="work">The running work a library switch stops, or <see langword="null"/> for none.</param>
public sealed class EditMetadataCommandHandler(
    ILibrarySession session,
    TimeProvider clock,
    IPublisher publisher,
    BulkUndoStore? undoStore = null,
    ISender? sender = null,
    ReviewUndoStack? reviewUndo = null,
    LibraryWorkRegistry? work = null)
    : IRequestHandler<EditMetadataCommand, EditMetadataResult>
{
    private const int TagCheckBatchSize = 100;

    /// <inheritdoc />
    public async Task<EditMetadataResult> Handle(EditMetadataCommand request, CancellationToken cancellationToken)
    {
        if (session.Current is not { } library || request.ItemIds.Count == 0 || (request.Edits.Count == 0 && request.Review is null))
        {
            return new EditMetadataResult([]);
        }

        // A bulk action, which a library switch stops: held until the end, so its last notification and activity entry
        // are stored before the library closes.
        using var running = request.ItemIds.Count > 1 ? work?.Begin(library, LibraryWorkKind.BulkAction, cancellationToken) : null;
        var token = running?.Token ?? cancellationToken;

        var (edits, error) = MetadataValidator.Validate(request.Edits);
        error ??= await CustomFieldEdits.CheckAsync(library, edits, token).ConfigureAwait(false);
        error ??= await CheckTagLimitAsync(library, request.ItemIds, edits, token).ConfigureAwait(false);

        // A RAW file hidden since the caller read it: the edits go to its picture too, which is the one shown (MFC-675).
        var mains = await library.Pairs.GetMainItemsAsync(request.ItemIds, token).ConfigureAwait(false);
        IReadOnlyDictionary<Id<MediaItem>, IReadOnlyList<MetadataEdit>> carried = error is null
            ? await CarryAsync(library, request.ItemIds, mains, edits, token).ConfigureAwait(false)
            : new Dictionary<Id<MediaItem>, IReadOnlyList<MetadataEdit>>();
        if (error is null)
        {
            foreach (var (pictureId, own) in carried)
            {
                error ??= await CheckTagLimitAsync(library, [pictureId], own, token).ConfigureAwait(false);
            }
        }

        if (error is not null)
        {
            return new EditMetadataResult([], error);
        }

        // Not before the checks: a refused edit leaves no new choice behind.
        if (edits.OfType<MetadataEdit.SetCustomChoice>().Any())
        {
            edits = await CustomFieldEdits.ResolveChoicesAsync(library, edits, publisher, token).ConfigureAwait(false);
            carried = await CarryAsync(library, request.ItemIds, mains, edits, token).ConfigureAwait(false);
        }

        // The files behind the edited items, whose copies an undo must find if their pair ends before it.
        var hidden = request.CaptureUndo || request.Review is not null
            ? await library.Pairs.GetPairsAsync([.. request.ItemIds.Union(mains.Values)], token).ConfigureAwait(false)
            : [];

        // Batches already written stay written if a later one fails, so the views hear about them either way. What
        // changed is kept per item, so the notification names only fields and tags that really changed.
        var written = new List<Id<MediaItem>>();
        var changes = new Dictionary<Id<MediaItem>, (HashSet<DescriptiveField> Fields, HashSet<Id<CustomField>> Custom, bool Tags)>();
        var before = new Dictionary<Id<MediaItem>, UserLayerSnapshot>();

        // A review action keeps every reviewed item as it was, for its undo: the metadata layer is taken as each item is
        // changed, the review state once its batch is stored, so only what really got written is undoable.
        var reviewLayers = new Dictionary<Id<MediaItem>, ReviewLayerSnapshot>();
        var reviewStates = new Dictionary<Id<MediaItem>, ReviewState>();
        var handled = 0;
        var completed = false;
        var operation = request.Operation ?? (request.Review is null
            ? MetadataOperation.Edit(request.ItemIds.Distinct().Count())
            : new MetadataOperation(MetadataOperationKind.Review));
        IReadOnlyList<Id<MediaItem>> reviewed = [];
        try
        {
            Func<ItemMetadata, bool> change = metadata =>
            {
                var now = clock.GetUtcNow();
                var fields = new HashSet<DescriptiveField>();
                var custom = new HashSet<Id<CustomField>>();
                var tags = false;
                var isCarried = carried.TryGetValue(metadata.ItemId, out var pictureEdits);

                // Undo sets the picture back, and a hidden file follows its picture when it is shown again.
                var snapshot = (request.CaptureUndo && !mains.ContainsKey(metadata.ItemId)) || (isCarried && request.Review is not null) ? metadata.CaptureUserLayer() : null;
                if (request.Review is not null && !isCarried)
                {
                    reviewLayers[metadata.ItemId] = metadata.CaptureReviewLayer();
                }

                foreach (var edit in pictureEdits ?? edits)
                {
                    if (edit.ApplyTo(metadata, now))
                    {
                        if (edit.ChangesEverything)
                        {
                            fields.UnionWith(DescriptiveFields.All);
                            tags = true;
                        }
                        else if (edit.ChangedField is { } field)
                        {
                            fields.Add(field);
                        }
                        else if (edit.ChangedCustomField is { } customField)
                        {
                            custom.Add(customField);
                        }
                        else
                        {
                            tags = true;
                        }
                    }
                }

                changes[metadata.ItemId] = (fields, custom, tags);
                var changed = fields.Count > 0 || custom.Count > 0 || tags;
                if (snapshot is not null && changed)
                {
                    before[metadata.ItemId] = snapshot;
                }

                if (!isCarried)
                {
                    request.Progress?.Report(++handled);
                }

                return changed;
            };
            if (carried.Count > 0)
            {
                await library.Metadata.UpdateManyAsync([.. carried.Keys], operation, change, written.AddRange, token).ConfigureAwait(false);
            }

            if (request.Review is { } outcome)
            {
                reviewed = await library.Items.ReviewAsync(
                    request.ItemIds,
                    operation,
                    change,
                    outcome,
                    clock.GetUtcNow(),
                    written.AddRange,
                    states =>
                    {
                        foreach (var (id, state) in states)
                        {
                            reviewStates[id] = state;
                        }
                    },
                    token).ConfigureAwait(false);
            }
            else
            {
                await library.Metadata.UpdateManyAsync(request.ItemIds, operation, change, written.AddRange, token).ConfigureAwait(false);
            }

            completed = true;
        }
        finally
        {
            if (request.CaptureUndo && undoStore is not null && written.Any(before.ContainsKey))
            {
                // Only what really got written can be put back; a batch that failed rolled back. An edit that wrote nothing
                // leaves the earlier operation alone.
                undoStore.Set(written.Where(before.ContainsKey).ToDictionary(id => id, id => before[id]), hidden);
            }

            if (request.Review is { } done && (reviewStates.Count > 0 || written.Any(carried.ContainsKey)))
            {
                var pictures = written.Where(carried.ContainsKey).ToDictionary(id => id, id => before[id]);
                await RecordReviewAsync(library, request, done, reviewLayers, reviewStates, pictures, hidden).ConfigureAwait(false);
            }

            if (written.Count > 0)
            {
                try
                {
                    await publisher.Publish(Describe(written, changes), CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception) when (!completed)
                {
                    // The write's own failure is the one to report, not a handler's that ran because of it.
                }

                // An edit of several items is an event of its own (E15-S04); editing one item is not. Review actions get
                // their own events with undo (E08-S03-T04).
                if (request.ItemIds.Count > 1 && request.Review is null && sender is not null)
                {
                    await sender.Send(
                        new RecordActivityCommand(
                            ActivityEventType.BulkEdit,
                            Counts: new Dictionary<string, long> { [ActivityCounts.Edited] = Shown().Count }) { Library = library },
                        CancellationToken.None).ConfigureAwait(false);
                }
            }
        }

        return new EditMetadataResult(Shown()) { ReviewedItemIds = reviewed, HiddenItemIds = [.. written.Where(mains.ContainsKey)] };

        // A pair counts once: a hidden file is left out when its picture was changed too.
        List<Id<MediaItem>> Shown()
        {
            var all = written.ToHashSet();
            return [.. written.Where(id => !mains.TryGetValue(id, out var main) || !all.Contains(main))];
        }
    }

    // The edits each picture gets for its hidden files. A picture that is edited itself needs none.
    private async Task<IReadOnlyDictionary<Id<MediaItem>, IReadOnlyList<MetadataEdit>>> CarryAsync(
        IOpenLibrary library,
        IReadOnlyCollection<Id<MediaItem>> itemIds,
        IReadOnlyDictionary<Id<MediaItem>, Id<MediaItem>> mains,
        IReadOnlyList<MetadataEdit> edits,
        CancellationToken cancellationToken)
    {
        var requested = itemIds.ToHashSet();
        var carried = new Dictionary<Id<MediaItem>, IReadOnlyList<MetadataEdit>>();
        foreach (var batch in mains.Where(pair => !requested.Contains(pair.Value)).Chunk(TagCheckBatchSize))
        {
            var loaded = await library.Metadata.GetManyAsync([.. batch.Select(pair => pair.Key)], cancellationToken).ConfigureAwait(false);
            foreach (var (rawId, pictureId) in batch)
            {
                List<MetadataEdit> own = [.. MetadataEdit.Carry(edits, loaded[rawId], clock.GetUtcNow())];
                if (own.Count > 0)
                {
                    carried[pictureId] = [.. carried.GetValueOrDefault(pictureId, []), .. own];
                }
            }
        }

        return carried;
    }

    private static ReviewUndoAction ToUndoAction(ReviewOutcome outcome) => outcome switch
    {
        ReviewOutcome.Accepted => ReviewUndoAction.Accept,
        ReviewOutcome.Rejected => ReviewUndoAction.Reject,
        _ => ReviewUndoAction.Edit,
    };

    // E08-S03-T04 (D630): the review action goes on the undo stack as one entry, also a bulk one stopped half way, and
    // into the activity log under Review.
    private async Task RecordReviewAsync(
        IOpenLibrary library,
        EditMetadataCommand request,
        ReviewOutcome outcome,
        Dictionary<Id<MediaItem>, ReviewLayerSnapshot> layers,
        Dictionary<Id<MediaItem>, ReviewState> states,
        IReadOnlyDictionary<Id<MediaItem>, UserLayerSnapshot> pictures,
        IReadOnlyCollection<ItemPair> hidden)
    {
        var itemIds = request.ItemIds.Distinct().Where(states.ContainsKey).ToList();
        // Only pictures of hidden files were written when the review itself failed or had nothing to review.
        reviewUndo?.Push(new ReviewUndoEntry(ToUndoAction(outcome), itemIds.Count > 0 ? itemIds : [.. pictures.Keys])
        {
            Snapshots = itemIds.ToDictionary(id => id, id => new ReviewItemSnapshot(layers[id], states[id])),
            Pictures = pictures,
            Hidden = hidden,
        });
        if (sender is not null && itemIds.Count > 0)
        {
            var count = outcome switch
            {
                ReviewOutcome.Accepted => ActivityCounts.Accepted,
                ReviewOutcome.Rejected => ActivityCounts.Rejected,
                _ => ActivityCounts.Edited,
            };
            await sender.Send(
                new RecordActivityCommand(
                    ActivityEventType.Review,
                    Counts: new Dictionary<string, long> { [count] = itemIds.Count },
                    ItemId: itemIds.Count == 1 ? itemIds[0] : null) { Library = library },
                CancellationToken.None).ConfigureAwait(false);
        }
    }

    // The 200-tag limit depends on what an item has, so the edits are tried on the loaded metadata first, without
    // storing it: a bulk edit that would push one item over the limit writes nothing, not even the batches before it.
    private async Task<MetadataValidationError?> CheckTagLimitAsync(
        IOpenLibrary library,
        IReadOnlyCollection<Id<MediaItem>> itemIds,
        IReadOnlyList<MetadataEdit> edits,
        CancellationToken cancellationToken)
    {
        if (!edits.Any(edit => edit.MayAddTags || edit is MetadataEdit.AddTag or MetadataEdit.ConfirmTag or MetadataEdit.AcceptTagSuggestion or MetadataEdit.AcceptRunTag
            or MetadataEdit.ResolveStagedRun or MetadataEdit.AcceptAllSuggestions or MetadataEdit.AcceptAiResults))
        {
            return null;
        }

        var now = clock.GetUtcNow();
        foreach (var batch in itemIds.Distinct().Chunk(TagCheckBatchSize))
        {
            var loaded = await library.Metadata.GetManyAsync(batch, cancellationToken).ConfigureAwait(false);
            foreach (var (itemId, metadata) in loaded)
            {
                var before = CountUserTags(metadata);
                foreach (var edit in edits)
                {
                    edit.ApplyTo(metadata, now);
                }

                var after = CountUserTags(metadata);
                if (after > MetadataLimits.UserTagsPerItem && after > before)
                {
                    return new MetadataValidationError(MetadataValidationCode.TooManyTags, Limit: MetadataLimits.UserTagsPerItem, ItemId: itemId);
                }
            }
        }

        return null;
    }

    private static int CountUserTags(ItemMetadata metadata) =>
        metadata.Tags.Where(tag => tag.Source == MetadataSource.User).Select(tag => tag.Tag).Distinct().Count();

    private static ItemsMetadataChanged Describe(
        IReadOnlyList<Id<MediaItem>> itemIds,
        Dictionary<Id<MediaItem>, (HashSet<DescriptiveField> Fields, HashSet<Id<CustomField>> Custom, bool Tags)> changes)
    {
        var fields = itemIds.SelectMany(id => changes[id].Fields).ToHashSet();
        var custom = itemIds.SelectMany(id => changes[id].Custom).ToHashSet();
        var change = (fields.Count > 0 ? ItemMetadataChange.Fields : 0) | (itemIds.Any(id => changes[id].Tags) ? ItemMetadataChange.Tags : 0)
            | (custom.Count > 0 ? ItemMetadataChange.CustomFields : 0);
        return new ItemsMetadataChanged(itemIds, change) { Fields = fields, CustomFields = custom };
    }
}
