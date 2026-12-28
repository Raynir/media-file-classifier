using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

/// <summary>
/// Merges matched package items into the library (E07-S09-T03) by the final merge rules (DNEW-1 of PR B) in one write
/// transaction (DNEW-2): the writer rolls it back when the merge is cancelled or fails. Package rows are rebuilt as
/// domain objects, so a newer AI run is applied with <see cref="ItemMetadata.ApplyRun"/> like a finished analysis.
/// </summary>
/// <param name="writer">The library's single writer.</param>
/// <param name="timeProvider">Clock, for the time an item goes back to Unreviewed.</param>
/// <param name="retainedPreviousRuns">Gets the library's run retention.</param>
/// <param name="committed">Told what a committed merge or choice wrote, so the repositories can raise their events: the
/// merger writes their tables itself, in its one transaction.</param>
/// <param name="logger">Gets a failure to announce what was committed.</param>
internal sealed partial class LibraryPackageMerger(
    LibraryWriter writer,
    TimeProvider timeProvider,
    Func<int> retainedPreviousRuns,
    Func<PackageMergeCommit, Task> committed,
    ILogger<LibraryPackageMerger>? logger = null) : ILibraryPackageMerger
{
    private const int ProgressEvery = 200;

    /// <inheritdoc />
    public async Task<PackageMergeResult> MergeAsync(
        string packagePath,
        IReadOnlyList<PackageMergePair> pairs,
        MetadataOperation operation,
        PackageMergeOptions? options = null,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentNullException.ThrowIfNull(pairs);
        ArgumentNullException.ThrowIfNull(operation);

        await using var package = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = packagePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await package.OpenAsync(cancellationToken).ConfigureAwait(false);
        var (result, commit) = await writer.ExecuteAsync(
            async (db, token) =>
            {
                var rows = new PackageRows(package);
                rows.Prepare();
                var merge = new Merge(db, rows, options ?? new PackageMergeOptions(), operation, timeProvider.GetUtcNow(), retainedPreviousRuns());
                await merge.LoadModelsAsync(token).ConfigureAwait(false);
                await merge.LoadCustomFieldsAsync(token).ConfigureAwait(false);
                var done = 0;
                foreach (var pair in pairs)
                {
                    token.ThrowIfCancellationRequested();
                    await merge.MergeItemAsync(pair, token).ConfigureAwait(false);
                    if (++done % ProgressEvery == 0)
                    {
                        progress?.Report(done);
                    }
                }

                progress?.Report(done);
                await merge.MergeLibraryDataAsync(token).ConfigureAwait(false);
                var merged = await merge.ResultAsync(token).ConfigureAwait(false);
                if (options?.Decision is { } decision)
                {
                    merged = decision.ForReport?.Invoke(merged) ?? merged;
                    await PackageImportReportStore.DecideAsync(db, merged.MergedPackageItemIds, PackageItemDecision.Merge, decision.At, merged, token).ConfigureAwait(false);
                    merge.Commit.Report = true;
                }

                options?.Committing?.Invoke();
                return (merged, merge.Commit);
            },
            cancellationToken).ConfigureAwait(false);
        await AnnounceAsync(commit).ConfigureAwait(false);
        return result;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The package merge was saved, but announcing it failed")]
    private static partial void LogAnnounceFailed(ILogger logger, Exception exception);

    // The write is committed, so a listener's failure must not look like a merge that was rolled back.
    private async Task AnnounceAsync(PackageMergeCommit commit)
    {
        try
        {
            await committed(commit).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (logger is not null)
            {
                LogAnnounceFailed(logger, exception);
            }
        }
    }

    private static bool IsNewer(DateTimeOffset? incoming, DateTimeOffset? target) =>
        incoming is { } time && (target is not { } other || time > other);

    private sealed partial class Merge(LibraryDbContext db, PackageRows rows, PackageMergeOptions options, MetadataOperation operation, DateTimeOffset now, int retained)
    {
        private readonly Dictionary<Id<ModelRegistration>, ModelRegistration> packageModels = [];
        private readonly Dictionary<Id<ModelRegistration>, Id<ModelRegistration>> modelMap = [];
        private readonly List<ModelRegistration> targetModels = [];
        private readonly List<ItemChange> changes = [];
        private readonly List<PackageMergeConflict> conflicts = [];
        private readonly Dictionary<Guid, List<Id<MediaItem>>> mergedItems = [];
        private int merged;
        private int skipped;

        public PackageMergeCommit Commit { get; } = new();

        public async Task LoadModelsAsync(CancellationToken cancellationToken)
        {
            targetModels.AddRange(await db.Models.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false));
            foreach (var model in rows.ReadModels())
            {
                packageModels[model.Id] = model;
            }

            LoadEmbeddingModels();
        }

        public async Task<PackageMergeResult> ResultAsync(CancellationToken cancellationToken)
        {
            var toEmbed = await FindItemsToEmbedAsync(cancellationToken).ConfigureAwait(false);
            return new PackageMergeResult(
                merged,
                [.. changes.Where(change => change.Kinds != PackageItemChangeKinds.None).Select(change => change.ToRecord())],
                conflicts,
                skipped)
            {
                LibraryData = libraryData,
                EmbeddedCount = changes.Count(change => change.Kinds.HasFlag(PackageItemChangeKinds.Embeddings)),
                UnavailableModels = unavailableModels,
                ItemsToEmbed = toEmbed,
                ItemsWithNewKeyframes = itemsWithNewKeyframes,
                MergedPackageItemIds = [.. mergedItems.Keys],
            };
        }

        public async Task MergeItemAsync(PackageMergePair pair, CancellationToken cancellationToken)
        {
            var target = pair.TargetItemId;
            var incoming = rows.ReadItem(pair.PackageItemId);
            var item = incoming is null
                ? null
                : await db.MediaItems.AsNoTracking().SingleOrDefaultAsync(entity => entity.Id == target, cancellationToken).ConfigureAwait(false);
            if (incoming is null || item is null || item.Status == MediaItemStatus.Excluded)
            {
                // Forgotten or removed since the matching.
                return;
            }

            merged++;
            if (!mergedItems.TryGetValue(pair.PackageItemId, out var targets))
            {
                mergedItems[pair.PackageItemId] = targets = [];
            }

            targets.Add(target);
            var change = new ItemChange(pair);
            changes.Add(change);
            var conflictsBefore = conflicts.Count;

            var metadata = await ItemMetadataRepository.LoadExistingAsync(db, target, cancellationToken).ConfigureAwait(false);
            var before = Effective(metadata);
            var snapshot = MetadataSnapshot.Of(metadata, operation.KeepsTagLayers);
            var signature = Signature(metadata);

            // Read once: an unknown source is counted once, however many steps use the tags.
            var packageTags = rows.ReadTags(pair.PackageItemId, target, ref skipped);
            var appliedRuns = await MergeRunsAsync(pair, metadata, packageTags, change, cancellationToken).ConfigureAwait(false);
            var user = metadata.UserValues.ToDictionary(value => value.Field);
            await MergeUserValuesAsync(pair, metadata, user, appliedRuns, change, cancellationToken).ConfigureAwait(false);
            var tags = metadata.Tags.ToList();
            var rejections = metadata.Rejections.ToList();
            var suggestions = metadata.TagSuggestions.ToList();
            await MergeTagsAsync(pair, packageTags, tags, rejections, suggestions, change, cancellationToken).ConfigureAwait(false);
            var technical = metadata.TechnicalValues.ToList();
            if (technical.Count == 0 && !pair.IsOfHiddenFile)
            {
                technical.AddRange(rows.ReadTechnicalValues(pair.PackageItemId, target, ref skipped));
                change.Add(technical.Count > 0, PackageItemChangeKinds.Technical);
            }

            if (!pair.IsOfHiddenFile && !tags.Any(tag => tag.Source == MetadataSource.Technical))
            {
                var incomingTags = packageTags.Where(tag => tag.Source == MetadataSource.Technical).ToList();
                tags.AddRange(incomingTags);
                change.Add(incomingTags.Count > 0, PackageItemChangeKinds.Technical);
            }

            var result = new ItemMetadata(target, technical, user.Values, metadata.Runs, metadata.AiValues, tags, rejections, suggestions, metadata.CustomValues);
            await MergeCustomValuesAsync(pair, result, change, cancellationToken).ConfigureAwait(false);
            if (Signature(result) != signature)
            {
                await ItemMetadataRepository.ReplaceAsync(db, result, snapshot, operation, now, cancellationToken).ConfigureAwait(false);
            }

            if (!pair.IsOfHiddenFile)
            {
                await MergeTechnicalMetadataAsync(pair, change, cancellationToken).ConfigureAwait(false);
            }

            var keyframes = await MergeKeyframesAsync(pair, change, cancellationToken).ConfigureAwait(false);
            await MergeTranscriptAsync(pair, appliedRuns, cancellationToken).ConfigureAwait(false);
            var isSearchable = await MergeEmbeddingsAsync(pair, keyframes, change, cancellationToken).ConfigureAwait(false);
            await SetAnalyzerStatesAsync(target, result, appliedRuns.Values, isSearchable, cancellationToken).ConfigureAwait(false);

            var (favorite, favoriteAt) = MergeFavorite(pair, item, incoming);
            var (review, outcome, reviewAt) = MergeReview(pair, item, incoming);
            if (pair.FillsOnly)
            {
                conflicts.RemoveRange(conflictsBefore, conflicts.Count - conflictsBefore);
            }

            change.Add(favorite != item.IsFavorite, PackageItemChangeKinds.Favorite);
            change.Add(review != item.ReviewStatus || outcome != item.ReviewOutcome, PackageItemChangeKinds.ReviewStatus);
            if (Effective(result) != before && review == ReviewStatus.Reviewed
                && !await IsReviewedAsMergedAsync(pair, item, incoming, result, packageTags, cancellationToken).ConfigureAwait(false))
            {
                // Not before either side's change, so a repeat import doesn't take the package's status after all.
                (review, outcome, reviewAt) = (ReviewStatus.Unreviewed, null, Latest(now, incoming.ReviewStatusChangedAt, item.ReviewStatusChangedAt));
                change.Add(true, PackageItemChangeKinds.ReturnedToReview);

                // Both sides are Unreviewed now, so there's nothing left to choose.
                conflicts.RemoveAll(conflict => conflict.Kind == PackageConflictKind.ReviewStatus
                    && conflict.TargetItemId == target && conflict.IncomingFlag == false);
            }

            if (isSearchable && item.Status == MediaItemStatus.Pending)
            {
                // Its embeddings came with the package, so nothing waits for the analysis any more (DNEW-6).
                item.ChangeStatus(MediaItemStatus.Indexed, now);
                await db.MediaItems.Where(entity => entity.Id == target).ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(entity => entity.Status, item.Status)
                        .SetProperty(entity => entity.StatusReason, item.StatusReason)
                        .SetProperty(entity => entity.StatusChangedAt, item.StatusChangedAt),
                    cancellationToken).ConfigureAwait(false);
            }

            if (favorite != item.IsFavorite || favoriteAt != item.FavoriteChangedAt
                || review != item.ReviewStatus || outcome != item.ReviewOutcome || reviewAt != item.ReviewStatusChangedAt)
            {
                await db.MediaItems.Where(entity => entity.Id == target).ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(entity => entity.IsFavorite, favorite)
                        .SetProperty(entity => entity.FavoriteChangedAt, favoriteAt)
                        .SetProperty(entity => entity.ReviewStatus, review)
                        .SetProperty(entity => entity.ReviewOutcome, outcome)
                        .SetProperty(entity => entity.ReviewStatusChangedAt, reviewAt),
                    cancellationToken).ConfigureAwait(false);
            }
        }

        private static DateTimeOffset Latest(DateTimeOffset time, params ReadOnlySpan<DateTimeOffset?> others)
        {
            foreach (var other in others)
            {
                time = other > time ? other.Value : time;
            }

            return time;
        }

        // Whether the package's later review was of exactly what the item shows now, so it still holds (a restore).
        private async Task<bool> IsReviewedAsMergedAsync(
            PackageMergePair pair,
            MediaItem item,
            PackageItemState incoming,
            ItemMetadata result,
            List<TagAssignment> packageTags,
            CancellationToken cancellationToken)
        {
            if (pair.IsOfHiddenFile || incoming.ReviewStatus != ReviewStatus.Reviewed || !IsNewer(incoming.ReviewStatusChangedAt, item.ReviewStatusChangedAt))
            {
                return false;
            }

            // Its unknown rows were counted when they were merged.
            var ignored = 0;
            var target = pair.TargetItemId;
            var runs = rows.ReadRuns(pair.PackageItemId).GroupBy(run => run.Analyzer).Select(group => group.Last()).ToList();
            var runIds = runs.ConvertAll(run => run.Id);
            var reviewed = new ItemMetadata(
                target,
                rows.ReadTechnicalValues(pair.PackageItemId, target, ref ignored),
                rows.ReadUserValues(pair.PackageItemId, ref ignored).Select(value => new UserFieldValue(
                    target, value.Field, value.Value, value.Origin, value.AcceptedFrom, value.UpdatedAt, null)),
                runs.Select(run => new AnalysisRun(
                    run.Id, target, run.Analyzer, run.ProviderId, run.ModelId, run.ModelVersion, run.PromptVersion,
                    run.StartedAt, run.CompletedAt, AnalysisRunStatus.Completed, null, isActive: true, run.RejectedAt)),
                runs.SelectMany(run => rows.ReadAiValues(run.Id, ref ignored).Select(value => new AiFieldValue(
                    run.Id, target, value.Field, value.Value, value.ModelId, value.Confidence, value.CreatedAt))),
                packageTags.Where(tag => tag.RunId is not { } run || runIds.Contains(run)),
                rows.ReadRejections(pair.PackageItemId, target),
                customValues: await ReadCustomValuesAsync(pair.PackageItemId, countSkipped: false, cancellationToken).ConfigureAwait(false));
            return Effective(reviewed) == Effective(result);
        }

        // The effective values, tags and custom field values, as text, to see whether the merge changed what the item shows.
        private static string Effective(ItemMetadata metadata) =>
            string.Join('\n', metadata.GetEffectiveValues().Select(value => $"{value.Field}={value.Value}").Order(StringComparer.Ordinal))
            + "\n#" + string.Join('\n', metadata.GetEffectiveTags().Select(tag => tag.Tag.Value.ToUpperInvariant()).Order(StringComparer.Ordinal))
            + "\n#" + string.Join('\n', metadata.CustomValues.Select(entry => $"{entry.FieldId}={entry.Value.ToLogValue().Text}").Order(StringComparer.Ordinal));

        // Everything ReplaceAsync writes, to skip a write that changes nothing (a repeat import).
        private static string Signature(ItemMetadata metadata) => string.Join(
            '\n',
            metadata.Runs.Select(run => $"r{run.Id.Value}{run.IsActive}{run.RejectedAt:o}")
                .Concat(metadata.UserValues.Select(value => $"u{value.Field}{PackageEncoding.Value(value.Value)}{value.Value.OtherForm}{value.UpdatedAt:o}{value.SuggestionRunId?.Value}"))
                .Concat(metadata.Tags.Select(tag => $"t{tag.Tag.Value}{tag.Source}{tag.RunId?.Value}{tag.CreatedAt:o}"))
                .Concat(metadata.Rejections.Select(rejection => $"x{rejection.Tag.Value}{rejection.RejectedAt:o}"))
                .Concat(metadata.TechnicalValues.Select(value => $"f{value.Field}{PackageEncoding.Value(value.Value)}"))
                .Concat(metadata.CustomValues.Select(entry => $"c{entry.FieldId}{entry.Value.ToLogValue().Text}{entry.UpdatedAt:o}"))
                .Concat(metadata.TagSuggestions.Select(suggestion => $"s{suggestion}"))
                .Order(StringComparer.Ordinal));

        private async Task<Dictionary<Id<AnalysisRun>, Id<AnalysisRun>>> MergeRunsAsync(
            PackageMergePair pair,
            ItemMetadata metadata,
            List<TagAssignment> packageTags,
            ItemChange change,
            CancellationToken cancellationToken)
        {
            var applied = new Dictionary<Id<AnalysisRun>, Id<AnalysisRun>>();
            foreach (var run in rows.ReadRuns(pair.PackageItemId))
            {
                if (metadata.Runs.FirstOrDefault(own => own.Id == run.Id) is { } same)
                {
                    // The same run: only a rejection on either side is kept.
                    if (run.RejectedAt is { } rejectedAt && same.RejectedAt is null && same.IsActive)
                    {
                        metadata.RejectActiveRun(same.Analyzer, rejectedAt);
                        change.Add(true, PackageItemChangeKinds.AiResults);
                    }

                    continue;
                }

                var active = metadata.GetActiveRun(run.Analyzer);
                if (pair.FillsOnly && (active is not null || metadata.GetStagedRun(run.Analyzer) is not null))
                {
                    continue;
                }

                if ((active is not null && !IsNewer(run.CompletedAt, active.CompletedAt))
                    || (metadata.GetStagedRun(run.Analyzer) is { } staged && !IsNewer(run.CompletedAt, staged.CompletedAt)))
                {
                    // Applying a run drops the staged one, so a later staged run stays for the user to decide.
                    continue;
                }

                var model = await MapModelAsync(run.ModelId, cancellationToken).ConfigureAwait(false);
                if (model is null)
                {
                    skipped++;
                    continue;
                }

                // A package item merged into two library items (or a run ID taken) needs a new run ID.
                var id = await db.AnalysisRuns.AnyAsync(other => other.Id == run.Id, cancellationToken).ConfigureAwait(false)
                    ? Id<AnalysisRun>.New()
                    : run.Id;
                var newRun = new AnalysisRun(
                    id, pair.TargetItemId, run.Analyzer, run.ProviderId, model.Value, run.ModelVersion, run.PromptVersion,
                    run.StartedAt, run.CompletedAt, AnalysisRunStatus.Completed, null, isActive: false, rejectedAt: null);
                var values = new List<AiFieldValue>();
                foreach (var value in rows.ReadAiValues(run.Id, ref skipped))
                {
                    values.Add(new AiFieldValue(
                        id,
                        pair.TargetItemId,
                        value.Field,
                        value.Value,
                        await MapModelAsync(value.ModelId, cancellationToken).ConfigureAwait(false) ?? model.Value,
                        value.Confidence,
                        value.CreatedAt));
                }

                var aiTags = new List<TagAssignment>();
                foreach (var tag in packageTags.Where(tag => tag.RunId == run.Id))
                {
                    aiTags.Add(new TagAssignment(
                        pair.TargetItemId,
                        tag.Tag,
                        MetadataSource.AI,
                        id,
                        tag.ModelId is { } tagModel ? await MapModelAsync(tagModel, cancellationToken).ConfigureAwait(false) ?? model : model,
                        tag.Confidence,
                        null,
                        null,
                        tag.CreatedAt,
                        tag.OtherForm,
                        tag.IsOtherFormDerived));
                }

                metadata.ApplyRun(newRun, values, aiTags, retained);
                if (run.RejectedAt is { } rejected)
                {
                    metadata.RejectActiveRun(run.Analyzer, rejected);
                }

                applied[run.Id] = id;
                change.Add(true, PackageItemChangeKinds.AiResults);
            }

            return applied;
        }

        private async Task MergeUserValuesAsync(
            PackageMergePair pair,
            ItemMetadata metadata,
            Dictionary<DescriptiveField, UserFieldValue> user,
            Dictionary<Id<AnalysisRun>, Id<AnalysisRun>> appliedRuns,
            ItemChange change,
            CancellationToken cancellationToken)
        {
            foreach (var value in rows.ReadUserValues(pair.PackageItemId, ref skipped))
            {
                if (!user.TryGetValue(value.Field, out var own))
                {
                    // A suggestion link survives only with its run: applied here, or the library's already.
                    var suggestion = value.SuggestionRunId is { } run ? appliedRuns.TryGetValue(run, out var mapped) ? mapped : run : (Id<AnalysisRun>?)null;
                    if (suggestion is { } link && !metadata.Runs.Any(own => own.Id == link && own.IsActive && !own.IsRejected))
                    {
                        suggestion = null;
                    }

                    user[value.Field] = new UserFieldValue(
                        pair.TargetItemId, value.Field, value.Value, value.Origin, await MapRunAsync(value.AcceptedFrom, cancellationToken).ConfigureAwait(false), value.UpdatedAt, suggestion);
                    change.Fields.Add(value.Field);
                    change.Add(true, PackageItemChangeKinds.UserValues);
                }
                else if (own.Value == value.Value)
                {
                    // Only the form in the other language is filled in: nothing the user sees changes, so it isn't reported.
                    if (own.Value.OtherForm is null && value.Value.OtherForm is { } form)
                    {
                        user[value.Field] = new UserFieldValue(
                            pair.TargetItemId, own.Field, own.Value.WithOtherForm(form), own.Origin, own.AcceptedFrom, own.UpdatedAt, own.SuggestionRunId);
                    }
                }
                else
                {
                    conflicts.Add(new PackageMergeConflict(
                        pair.TargetItemId,
                        pair.PackageItemId,
                        PackageConflictKind.UserValue,
                        Field: value.Field,
                        Incoming: value.Value,
                        IncomingChangedAt: value.UpdatedAt));
                }
            }
        }

        private async Task MergeTagsAsync(
            PackageMergePair pair,
            List<TagAssignment> packageTags,
            List<TagAssignment> tags,
            List<TagRejection> rejections,
            List<TagSuggestion> suggestions,
            ItemChange change,
            CancellationToken cancellationToken)
        {
            foreach (var tag in packageTags.Where(tag => tag.Source == MetadataSource.User))
            {
                if (tags.Any(own => own.Source == MetadataSource.User && own.Tag == tag.Tag))
                {
                    continue;
                }

                if (rejections.FirstOrDefault(own => own.Tag == tag.Tag) is { } rejection)
                {
                    if (pair.FillsOnly)
                    {
                        continue;
                    }

                    if (tag.CreatedAt == rejection.RejectedAt)
                    {
                        AddTagConflict(pair, tag.Tag, true, tag.CreatedAt, tag.OtherForm, tag.IsOtherFormDerived);
                        continue;
                    }

                    if (tag.CreatedAt < rejection.RejectedAt)
                    {
                        continue;
                    }

                    rejections.Remove(rejection);
                }

                tags.Add(new TagAssignment(
                    pair.TargetItemId,
                    tag.Tag,
                    MetadataSource.User,
                    null,
                    null,
                    null,
                    tag.Origin ?? UserValueOrigin.Edited,
                    await MapRunAsync(tag.AcceptedFrom, cancellationToken).ConfigureAwait(false),
                    tag.CreatedAt,
                    tag.OtherForm,
                    tag.IsOtherFormDerived));

                // The tag answers a suggestion about it, as when the user adds or removes one.
                suggestions.RemoveAll(suggestion => suggestion.Tag == tag.Tag);
                change.TagsAdded++;
                change.Add(true, PackageItemChangeKinds.Tags);
            }

            foreach (var rejection in rows.ReadRejections(pair.PackageItemId, pair.TargetItemId))
            {
                if (rejections.Any(own => own.Tag == rejection.Tag))
                {
                    continue;
                }

                if (tags.FirstOrDefault(own => own.Source == MetadataSource.User && own.Tag == rejection.Tag) is { } own)
                {
                    if (pair.FillsOnly)
                    {
                        continue;
                    }

                    if (own.CreatedAt == rejection.RejectedAt)
                    {
                        AddTagConflict(pair, rejection.Tag, false, rejection.RejectedAt);
                        continue;
                    }

                    if (rejection.RejectedAt < own.CreatedAt)
                    {
                        continue;
                    }

                    tags.Remove(own);
                }

                suggestions.RemoveAll(suggestion => suggestion.Tag == rejection.Tag);
                rejections.Add(rejection with { RejectedFrom = await MapRunAsync(rejection.RejectedFrom, cancellationToken).ConfigureAwait(false) });
                change.Add(true, PackageItemChangeKinds.Tags);
            }
        }

        private void AddTagConflict(
            PackageMergePair pair,
            TagName tag,
            bool incomingHasTag,
            DateTimeOffset at,
            string? otherForm = null,
            bool otherFormDerived = false) =>
            conflicts.Add(new PackageMergeConflict(
                pair.TargetItemId,
                pair.PackageItemId,
                PackageConflictKind.Tag,
                Tag: tag,
                IncomingFlag: incomingHasTag,
                IncomingChangedAt: at,
                IncomingOtherForm: otherForm,
                IncomingIsOtherFormDerived: otherFormDerived));

        private (bool Favorite, DateTimeOffset? At) MergeFavorite(PackageMergePair pair, MediaItem item, PackageItemState incoming)
        {
            if (incoming.IsFavorite == item.IsFavorite || (pair.FillsOnly && !incoming.IsFavorite))
            {
                return (item.IsFavorite, item.FavoriteChangedAt);
            }

            if (IsNewer(incoming.FavoriteChangedAt, item.FavoriteChangedAt)
                || (pair.FillsOnly && !IsNewer(item.FavoriteChangedAt, incoming.FavoriteChangedAt)))
            {
                return (incoming.IsFavorite, incoming.FavoriteChangedAt);
            }

            if (!IsNewer(item.FavoriteChangedAt, incoming.FavoriteChangedAt))
            {
                conflicts.Add(new PackageMergeConflict(
                    pair.TargetItemId,
                    pair.PackageItemId,
                    PackageConflictKind.Favorite,
                    IncomingFlag: incoming.IsFavorite,
                    IncomingChangedAt: incoming.FavoriteChangedAt));
            }

            return (item.IsFavorite, item.FavoriteChangedAt);
        }

        private (ReviewStatus Status, ReviewOutcome? Outcome, DateTimeOffset? At) MergeReview(PackageMergePair pair, MediaItem item, PackageItemState incoming)
        {
            var own = (item.ReviewStatus, item.ReviewOutcome, item.ReviewStatusChangedAt);
            if (pair.IsOfHiddenFile)
            {
                // Each file of a pair keeps its own, so AI results nobody saw don't count as reviewed.
                return own;
            }

            if (incoming.ReviewStatus is not { } status)
            {
                // A newer format's status: nothing to compare (D075).
                skipped++;
                return own;
            }

            if (status == item.ReviewStatus && incoming.ReviewOutcome == item.ReviewOutcome)
            {
                return own;
            }

            if (IsNewer(incoming.ReviewStatusChangedAt, item.ReviewStatusChangedAt))
            {
                return (status, incoming.ReviewOutcome, incoming.ReviewStatusChangedAt);
            }

            if (!IsNewer(item.ReviewStatusChangedAt, incoming.ReviewStatusChangedAt))
            {
                conflicts.Add(new PackageMergeConflict(
                    pair.TargetItemId,
                    pair.PackageItemId,
                    PackageConflictKind.ReviewStatus,
                    IncomingFlag: status == ReviewStatus.Reviewed,
                    IncomingOutcome: incoming.ReviewOutcome,
                    IncomingChangedAt: incoming.ReviewStatusChangedAt));
            }

            return own;
        }

        private async Task<RunReference?> MapRunAsync(RunReference? run, CancellationToken cancellationToken) =>
            run is not null && await MapModelAsync(run.ModelId, cancellationToken).ConfigureAwait(false) is { } model ? run with { ModelId = model } : run;

        // Matches a package model to the library's by file hash, else by provider, name and version (DNEW-1); an
        // unknown one is added, so the provenance of merged runs stays complete.
        private async Task<Id<ModelRegistration>?> MapModelAsync(Id<ModelRegistration> packageId, CancellationToken cancellationToken)
        {
            if (modelMap.TryGetValue(packageId, out var known))
            {
                return known;
            }

            if (!packageModels.TryGetValue(packageId, out var model))
            {
                return null;
            }

            var match = FindModel(model);
            if (match is null)
            {
                var id = targetModels.Any(own => own.Id == model.Id) ? Id<ModelRegistration>.New() : model.Id;
                match = new ModelRegistration(id, model.ProviderId, model.ModelName, model.Version, model.FileHash, model.EmbeddingDimension, model.RegisteredAt);
                db.Models.Add(match);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                db.ChangeTracker.Clear();
                targetModels.Add(match);
            }

            modelMap[packageId] = match.Id;
            return match.Id;
        }

        private ModelRegistration? FindModel(ModelRegistration model) =>
            targetModels.FirstOrDefault(own => own.FileHash is not null && model.FileHash is not null
                && string.Equals(own.FileHash, model.FileHash, StringComparison.OrdinalIgnoreCase))
            ?? targetModels.FirstOrDefault(own => (own.FileHash is null || model.FileHash is null)
                && own.ProviderId == model.ProviderId && own.ModelName == model.ModelName && own.Version == model.Version);
    }

    // What the merge changed on one pair so far.
    private sealed class ItemChange(PackageMergePair pair)
    {
        public PackageMergePair Pair { get; } = pair;

        public PackageItemChangeKinds Kinds { get; private set; }

        public List<DescriptiveField> Fields { get; } = [];

        public int TagsAdded { get; set; }

        public int CollectionsAdded { get; set; }

        public void Add(bool isChanged, PackageItemChangeKinds kind)
        {
            if (isChanged)
            {
                Kinds |= kind;
            }
        }

        public PackageItemChange ToRecord() => new(Pair.PackageItemId, Pair.TargetItemId, Kinds, Fields, TagsAdded, CollectionsAdded);
    }
}

/// <summary>
/// What a committed merge wrote, for the repositories' change events.
/// </summary>
internal sealed class PackageMergeCommit
{
    /// <summary>
    /// Gets the item and model of each embedding set written.
    /// </summary>
    public List<(Id<MediaItem> ItemId, Id<ModelRegistration> ModelId)> Embeddings { get; } = [];

    /// <summary>
    /// Gets or sets whether collections or memberships were written.
    /// </summary>
    public bool Collections { get; set; }

    /// <summary>
    /// Gets or sets whether saved searches were written.
    /// </summary>
    public bool SavedSearches { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether decisions were stored in the import's report.
    /// </summary>
    public bool Report { get; set; }
}
