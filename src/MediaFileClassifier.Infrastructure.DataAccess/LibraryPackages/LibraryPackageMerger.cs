using System.Text.Json;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using MediaFileClassifier.Infrastructure.DataAccess.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using T = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.LibraryPackageFormat.Tables;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

/// <summary>
/// Merges matched package items into the library (E07-S09-T03) by the final merge rules (DNEW-1 of PR B) in one write
/// transaction (DNEW-2): the writer rolls it back when the merge is cancelled or fails. Package rows are rebuilt as
/// domain objects, so a newer AI run is applied with <see cref="ItemMetadata.ApplyRun"/> like a finished analysis.
/// </summary>
/// <param name="writer">The library's single writer.</param>
/// <param name="timeProvider">Clock, for the time an item goes back to Unreviewed.</param>
/// <param name="retainedPreviousRuns">Gets the library's run retention.</param>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "SQL from constants; values are parameters.")]
internal sealed class LibraryPackageMerger(LibraryWriter writer, TimeProvider timeProvider, Func<int> retainedPreviousRuns) : ILibraryPackageMerger
{
    private const int ProgressEvery = 200;

    /// <inheritdoc />
    public async Task<PackageMergeResult> MergeAsync(
        string packagePath,
        IReadOnlyList<PackageMergePair> pairs,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentNullException.ThrowIfNull(pairs);

        await using var package = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = packagePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await package.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await writer.ExecuteAsync(
            async (db, token) =>
            {
                var merge = new Merge(db, new PackageRows(package), timeProvider.GetUtcNow(), retainedPreviousRuns());
                await merge.LoadModelsAsync(token).ConfigureAwait(false);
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
                return merge.Result(done);
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static bool IsNewer(DateTimeOffset? incoming, DateTimeOffset? target) =>
        incoming is { } time && (target is not { } other || time > other);

    private sealed class Merge(LibraryDbContext db, PackageRows rows, DateTimeOffset now, int retained)
    {
        private readonly Dictionary<Id<ModelRegistration>, ModelRegistration> packageModels = [];
        private readonly Dictionary<Id<ModelRegistration>, Id<ModelRegistration>> modelMap = [];
        private readonly List<ModelRegistration> targetModels = [];
        private readonly HashSet<Id<MediaItem>> changed = [];
        private readonly HashSet<Id<MediaItem>> toReview = [];
        private readonly List<PackageMergeConflict> conflicts = [];
        private int skipped;

        public async Task LoadModelsAsync(CancellationToken cancellationToken)
        {
            targetModels.AddRange(await db.Models.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false));
            foreach (var model in rows.ReadModels())
            {
                packageModels[model.Id] = model;
            }
        }

        public PackageMergeResult Result(int merged) => new(merged, [.. changed], [.. toReview], conflicts, skipped);

        public async Task MergeItemAsync(PackageMergePair pair, CancellationToken cancellationToken)
        {
            var target = pair.TargetItemId;
            var incoming = rows.ReadItem(pair.PackageItemId);
            if (incoming is null)
            {
                return;
            }

            var item = await db.MediaItems.AsNoTracking().SingleAsync(entity => entity.Id == target, cancellationToken).ConfigureAwait(false);
            var metadata = await ItemMetadataRepository.LoadExistingAsync(db, target, cancellationToken).ConfigureAwait(false);
            var before = Effective(metadata);
            var signature = Signature(metadata);

            var appliedRuns = await MergeRunsAsync(pair, metadata, cancellationToken).ConfigureAwait(false);
            var user = metadata.UserValues.ToDictionary(value => value.Field);
            MergeUserValues(pair, user, appliedRuns);
            var tags = metadata.Tags.ToList();
            var rejections = metadata.Rejections.ToList();
            MergeTags(pair, tags, rejections);
            var technical = metadata.TechnicalValues.ToList();
            if (technical.Count == 0)
            {
                technical.AddRange(rows.ReadTechnicalValues(pair.PackageItemId, target, ref skipped));
            }

            if (!tags.Any(tag => tag.Source == MetadataSource.Technical))
            {
                tags.AddRange(rows.ReadTags(pair.PackageItemId, target, ref skipped).Where(tag => tag.Source == MetadataSource.Technical));
            }

            var merged = new ItemMetadata(target, technical, user.Values, metadata.Runs, metadata.AiValues, tags, rejections, metadata.TagSuggestions);
            if (Signature(merged) != signature)
            {
                await ItemMetadataRepository.ReplaceAsync(db, merged, cancellationToken).ConfigureAwait(false);
                changed.Add(target);
            }

            var (favorite, favoriteAt) = MergeFavorite(pair, item, incoming);
            var (review, outcome, reviewAt) = MergeReview(pair, item, incoming);
            if (Effective(merged) != before && review == ReviewStatus.Reviewed)
            {
                (review, outcome, reviewAt) = (ReviewStatus.Unreviewed, null, now);
                toReview.Add(target);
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
                changed.Add(target);
            }
        }

        // The effective values and tags, as text, to see whether the merge changed what the item shows.
        private static string Effective(ItemMetadata metadata) =>
            string.Join('\n', metadata.GetEffectiveValues().Select(value => $"{value.Field}={value.Value}").Order(StringComparer.Ordinal))
            + "\n#" + string.Join('\n', metadata.GetEffectiveTags().Select(tag => tag.Tag.Value.ToUpperInvariant()).Order(StringComparer.Ordinal));

        // Everything ReplaceAsync writes, to skip a write that changes nothing (a repeat import).
        private static string Signature(ItemMetadata metadata) => string.Join(
            '\n',
            metadata.Runs.Select(run => $"r{run.Id.Value}{run.IsActive}{run.RejectedAt:o}")
                .Concat(metadata.UserValues.Select(value => $"u{value.Field}{PackageEncoding.Value(value.Value)}{value.Value.OtherForm}{value.UpdatedAt:o}{value.SuggestionRunId?.Value}"))
                .Concat(metadata.Tags.Select(tag => $"t{tag.Tag.Value}{tag.Source}{tag.RunId?.Value}{tag.CreatedAt:o}"))
                .Concat(metadata.Rejections.Select(rejection => $"x{rejection.Tag.Value}{rejection.RejectedAt:o}"))
                .Concat(metadata.TechnicalValues.Select(value => $"f{value.Field}{PackageEncoding.Value(value.Value)}"))
                .Concat(metadata.TagSuggestions.Select(suggestion => $"s{suggestion}"))
                .Order(StringComparer.Ordinal));

        private async Task<Dictionary<Id<AnalysisRun>, Id<AnalysisRun>>> MergeRunsAsync(
            PackageMergePair pair,
            ItemMetadata metadata,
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
                    }

                    continue;
                }

                var active = metadata.GetActiveRun(run.Analyzer);
                if (active is not null && !IsNewer(run.CompletedAt, active.CompletedAt))
                {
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
                foreach (var tag in rows.ReadTags(pair.PackageItemId, pair.TargetItemId, ref skipped).Where(tag => tag.RunId == run.Id))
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
            }

            return applied;
        }

        private void MergeUserValues(
            PackageMergePair pair,
            Dictionary<DescriptiveField, UserFieldValue> user,
            Dictionary<Id<AnalysisRun>, Id<AnalysisRun>> appliedRuns)
        {
            foreach (var value in rows.ReadUserValues(pair.PackageItemId, ref skipped))
            {
                if (!user.TryGetValue(value.Field, out var own))
                {
                    // A suggestion link survives only with a run applied here.
                    var suggestion = value.SuggestionRunId is { } run && appliedRuns.TryGetValue(run, out var mapped) ? mapped : (Id<AnalysisRun>?)null;
                    user[value.Field] = new UserFieldValue(
                        pair.TargetItemId, value.Field, value.Value, value.Origin, MapRun(value.AcceptedFrom), value.UpdatedAt, suggestion);
                }
                else if (own.Value != value.Value || own.Value.OtherForm != value.Value.OtherForm)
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

        private void MergeTags(PackageMergePair pair, List<TagAssignment> tags, List<TagRejection> rejections)
        {
            foreach (var tag in rows.ReadTags(pair.PackageItemId, pair.TargetItemId, ref skipped).Where(tag => tag.Source == MetadataSource.User))
            {
                if (tags.Any(own => own.Source == MetadataSource.User && own.Tag == tag.Tag))
                {
                    continue;
                }

                if (rejections.FirstOrDefault(own => own.Tag == tag.Tag) is { } rejection)
                {
                    if (tag.CreatedAt == rejection.RejectedAt)
                    {
                        AddTagConflict(pair, tag.Tag, true, tag.CreatedAt);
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
                    MapRun(tag.AcceptedFrom),
                    tag.CreatedAt,
                    tag.OtherForm,
                    tag.IsOtherFormDerived));
            }

            foreach (var rejection in rows.ReadRejections(pair.PackageItemId, pair.TargetItemId))
            {
                if (rejections.Any(own => own.Tag == rejection.Tag))
                {
                    continue;
                }

                if (tags.FirstOrDefault(own => own.Source == MetadataSource.User && own.Tag == rejection.Tag) is { } own)
                {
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

                rejections.Add(rejection with { RejectedFrom = MapRun(rejection.RejectedFrom) });
            }
        }

        private void AddTagConflict(PackageMergePair pair, TagName tag, bool incomingHasTag, DateTimeOffset at) =>
            conflicts.Add(new PackageMergeConflict(
                pair.TargetItemId, pair.PackageItemId, PackageConflictKind.Tag, Tag: tag, IncomingFlag: incomingHasTag, IncomingChangedAt: at));

        private (bool Favorite, DateTimeOffset? At) MergeFavorite(PackageMergePair pair, MediaItem item, PackageItemState incoming)
        {
            if (incoming.IsFavorite == item.IsFavorite)
            {
                return (item.IsFavorite, item.FavoriteChangedAt);
            }

            if (IsNewer(incoming.FavoriteChangedAt, item.FavoriteChangedAt))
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
            if (incoming.ReviewStatus == item.ReviewStatus && incoming.ReviewOutcome == item.ReviewOutcome)
            {
                return own;
            }

            if (IsNewer(incoming.ReviewStatusChangedAt, item.ReviewStatusChangedAt))
            {
                return (incoming.ReviewStatus, incoming.ReviewOutcome, incoming.ReviewStatusChangedAt);
            }

            if (!IsNewer(item.ReviewStatusChangedAt, incoming.ReviewStatusChangedAt))
            {
                conflicts.Add(new PackageMergeConflict(
                    pair.TargetItemId,
                    pair.PackageItemId,
                    PackageConflictKind.ReviewStatus,
                    IncomingFlag: incoming.ReviewStatus == ReviewStatus.Reviewed,
                    IncomingOutcome: incoming.ReviewOutcome,
                    IncomingChangedAt: incoming.ReviewStatusChangedAt));
            }

            return own;
        }

        private RunReference? MapRun(RunReference? run) =>
            run is not null && modelMap.TryGetValue(run.ModelId, out var model) ? run with { ModelId = model } : run;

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

            var match = targetModels.FirstOrDefault(own => own.FileHash is not null && model.FileHash is not null
                    && string.Equals(own.FileHash, model.FileHash, StringComparison.OrdinalIgnoreCase))
                ?? targetModels.FirstOrDefault(own => (own.FileHash is null || model.FileHash is null)
                    && own.ProviderId == model.ProviderId && own.ModelName == model.ModelName && own.Version == model.Version);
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
    }

    /// <summary>
    /// The favorite and review state of a package item.
    /// </summary>
    private sealed record PackageItemState(
        bool IsFavorite,
        DateTimeOffset? FavoriteChangedAt,
        ReviewStatus ReviewStatus,
        ReviewOutcome? ReviewOutcome,
        DateTimeOffset? ReviewStatusChangedAt);

    private sealed record PackageRun(
        Id<AnalysisRun> Id,
        string Analyzer,
        string ProviderId,
        Id<ModelRegistration> ModelId,
        string? ModelVersion,
        string? PromptVersion,
        DateTimeOffset StartedAt,
        DateTimeOffset CompletedAt,
        DateTimeOffset? RejectedAt);

    private sealed record PackageAiValue(DescriptiveField Field, FieldValue Value, Id<ModelRegistration> ModelId, double? Confidence, DateTimeOffset CreatedAt);

    private sealed record PackageUserValue(
        DescriptiveField Field,
        FieldValue Value,
        UserValueOrigin Origin,
        RunReference? AcceptedFrom,
        Id<AnalysisRun>? SuggestionRunId,
        DateTimeOffset UpdatedAt);

    /// <summary>
    /// Reads one package item's rows as domain values. SQLite reads synchronously; the merge runs on the writer.
    /// </summary>
    private sealed class PackageRows(SqliteConnection connection)
    {
        public IEnumerable<ModelRegistration> ReadModels()
        {
            using var command = Command($"SELECT id, provider_id, model_name, version, file_hash, embedding_dimension, registered_at FROM {T.ModelRegistrations}");
            using var reader = command.ExecuteReader();
            var models = new List<ModelRegistration>();
            while (reader.Read())
            {
                models.Add(new ModelRegistration(
                    new Id<ModelRegistration>(PackageEncoding.ReadGuid((byte[])reader[0])),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetInt32(5),
                    PackageEncoding.ReadTime(reader.GetString(6))));
            }

            return models;
        }

        public PackageItemState? ReadItem(Guid itemId)
        {
            using var command = Command(
                $"SELECT is_favorite, favorite_changed_at, review_status, review_outcome, review_status_changed_at FROM {T.Items} WHERE id = $id",
                itemId);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            return new PackageItemState(
                reader.GetInt64(0) != 0,
                Time(reader, 1),
                PackageEncoding.ReadName<ReviewStatus>(reader.GetString(2)) ?? ReviewStatus.Unreviewed,
                reader.IsDBNull(3) ? null : PackageEncoding.ReadName<ReviewOutcome>(reader.GetString(3)),
                Time(reader, 4));
        }

        public List<PackageRun> ReadRuns(Guid itemId)
        {
            using var command = Command(
                $"SELECT id, analyzer, provider_id, model_id, model_version, prompt_version, started_at, completed_at, rejected_at FROM {T.AnalysisRuns} WHERE item_id = $id ORDER BY completed_at",
                itemId);
            using var reader = command.ExecuteReader();
            var runs = new List<PackageRun>();
            while (reader.Read())
            {
                runs.Add(new PackageRun(
                    new Id<AnalysisRun>(PackageEncoding.ReadGuid((byte[])reader[0])),
                    reader.GetString(1),
                    reader.GetString(2),
                    new Id<ModelRegistration>(PackageEncoding.ReadGuid((byte[])reader[3])),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    PackageEncoding.ReadTime(reader.GetString(6)),
                    PackageEncoding.ReadTime(reader.GetString(7)),
                    Time(reader, 8)));
            }

            return runs;
        }

        public List<PackageAiValue> ReadAiValues(Id<AnalysisRun> runId, ref int skipped)
        {
            using var command = Command(
                $"SELECT field, value, is_list, other_form, model_id, confidence, created_at FROM {T.AiFieldValues} WHERE run_id = $id",
                runId.Value);
            using var reader = command.ExecuteReader();
            var values = new List<PackageAiValue>();
            while (reader.Read())
            {
                if (PackageEncoding.ReadName<DescriptiveField>(reader.GetString(0)) is not { } field)
                {
                    skipped++;
                    continue;
                }

                values.Add(new PackageAiValue(
                    field,
                    Value(reader, 1),
                    new Id<ModelRegistration>(PackageEncoding.ReadGuid((byte[])reader[4])),
                    reader.IsDBNull(5) ? null : reader.GetDouble(5),
                    PackageEncoding.ReadTime(reader.GetString(6))));
            }

            return values;
        }

        public List<PackageUserValue> ReadUserValues(Guid itemId, ref int skipped)
        {
            using var command = Command(
                $"SELECT field, value, is_list, other_form, origin, accepted_from, suggestion_run_id, updated_at FROM {T.UserFieldValues} WHERE item_id = $id",
                itemId);
            using var reader = command.ExecuteReader();
            var values = new List<PackageUserValue>();
            while (reader.Read())
            {
                var field = PackageEncoding.ReadName<DescriptiveField>(reader.GetString(0));
                var origin = PackageEncoding.ReadName<UserValueOrigin>(reader.GetString(4));
                if (field is null || origin is null)
                {
                    skipped++;
                    continue;
                }

                var accepted = reader.IsDBNull(5) ? null : ReadRun(reader.GetString(5));
                values.Add(new PackageUserValue(
                    field.Value,
                    Value(reader, 1),
                    accepted is null ? UserValueOrigin.Edited : origin.Value,
                    origin == UserValueOrigin.Accepted ? accepted : null,
                    reader.IsDBNull(6) ? null : new Id<AnalysisRun>(PackageEncoding.ReadGuid((byte[])reader[6])),
                    PackageEncoding.ReadTime(reader.GetString(7))));
            }

            return values;
        }

        public List<TagAssignment> ReadTags(Guid itemId, Id<MediaItem> target, ref int skipped)
        {
            using var command = Command(
                $"SELECT tag, source, run_id, model_id, confidence, origin, accepted_from, other_form, other_form_derived, created_at FROM {T.TagAssignments} WHERE item_id = $id",
                itemId);
            using var reader = command.ExecuteReader();
            var tags = new List<TagAssignment>();
            while (reader.Read())
            {
                if (PackageEncoding.ReadName<MetadataSource>(reader.GetString(1)) is not { } source)
                {
                    skipped++;
                    continue;
                }

                var origin = reader.IsDBNull(5) ? null : PackageEncoding.ReadName<UserValueOrigin>(reader.GetString(5));
                var accepted = reader.IsDBNull(6) ? null : ReadRun(reader.GetString(6));
                if (source == MetadataSource.User)
                {
                    origin = accepted is null ? UserValueOrigin.Edited : origin ?? UserValueOrigin.Accepted;
                }

                tags.Add(new TagAssignment(
                    target,
                    TagName.From(reader.GetString(0)),
                    source,
                    reader.IsDBNull(2) ? null : new Id<AnalysisRun>(PackageEncoding.ReadGuid((byte[])reader[2])),
                    reader.IsDBNull(3) ? null : new Id<ModelRegistration>(PackageEncoding.ReadGuid((byte[])reader[3])),
                    reader.IsDBNull(4) ? null : reader.GetDouble(4),
                    source == MetadataSource.User ? origin : null,
                    source == MetadataSource.User && origin == UserValueOrigin.Accepted ? accepted : null,
                    PackageEncoding.ReadTime(reader.GetString(9)),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    !reader.IsDBNull(8) && reader.GetInt64(8) != 0));
            }

            return tags;
        }

        public List<TagRejection> ReadRejections(Guid itemId, Id<MediaItem> target)
        {
            using var command = Command($"SELECT tag, rejected_from, rejected_at FROM {T.TagRejections} WHERE item_id = $id", itemId);
            using var reader = command.ExecuteReader();
            var rejections = new List<TagRejection>();
            while (reader.Read())
            {
                rejections.Add(new TagRejection(
                    target,
                    TagName.From(reader.GetString(0)),
                    reader.IsDBNull(1) ? null : ReadRun(reader.GetString(1)),
                    PackageEncoding.ReadTime(reader.GetString(2))));
            }

            return rejections;
        }

        public List<TechnicalFieldValue> ReadTechnicalValues(Guid itemId, Id<MediaItem> target, ref int skipped)
        {
            using var command = Command($"SELECT field, value, is_list, other_form, read_at FROM {T.TechnicalFieldValues} WHERE item_id = $id", itemId);
            using var reader = command.ExecuteReader();
            var values = new List<TechnicalFieldValue>();
            while (reader.Read())
            {
                if (PackageEncoding.ReadName<DescriptiveField>(reader.GetString(0)) is not { } field)
                {
                    skipped++;
                    continue;
                }

                values.Add(new TechnicalFieldValue(target, field, Value(reader, 1), PackageEncoding.ReadTime(reader.GetString(4))));
            }

            return values;
        }

        private static DateTimeOffset? Time(SqliteDataReader reader, int ordinal) =>
            reader.IsDBNull(ordinal) ? null : PackageEncoding.ReadTime(reader.GetString(ordinal));

        // value, is_list, other_form at ordinal, +1, +2.
        private static FieldValue Value(SqliteDataReader reader, int ordinal)
        {
            var text = reader.GetString(ordinal);
            var value = reader.GetInt64(ordinal + 1) != 0
                ? FieldValue.FromList(JsonSerializer.Deserialize(text, DataAccessJsonContext.Default.StringArray) ?? [])
                : FieldValue.FromText(text);
            return reader.IsDBNull(ordinal + 2) ? value : value.WithOtherForm(reader.GetString(ordinal + 2));
        }

        private static RunReference? ReadRun(string json)
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            return new RunReference(
                new Id<AnalysisRun>(root.GetProperty("run_id").GetGuid()),
                root.GetProperty("analyzer").GetString() ?? string.Empty,
                new Id<ModelRegistration>(root.GetProperty("model_id").GetGuid()),
                root.GetProperty("prompt_version").ValueKind == JsonValueKind.Null ? null : root.GetProperty("prompt_version").GetString(),
                PackageEncoding.ReadTime(root.GetProperty("run_at").GetString() ?? string.Empty));
        }

        private SqliteCommand Command(string sql, Guid? id = null)
        {
            var command = connection.CreateCommand();
            command.CommandText = sql;
            if (id is { } value)
            {
                command.Parameters.AddWithValue("$id", PackageEncoding.Guid(value));
            }

            return command;
        }
    }
}
