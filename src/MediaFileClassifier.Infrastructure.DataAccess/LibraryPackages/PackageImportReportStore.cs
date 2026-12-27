using System.Globalization;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

/// <summary>
/// Stores the last metadata import's report in the library (schema 32, D935). The items and matches of a big package
/// are written with prepared commands: 100k tracked entities would hold the writer and memory for seconds.
/// </summary>
/// <param name="connections">Connection factory of the library.</param>
/// <param name="writer">Writer of the library.</param>
/// <param name="logger">Logs listeners of <see cref="Changed"/> that fail.</param>
internal sealed partial class PackageImportReportStore(
    LibraryConnectionFactory connections,
    LibraryWriter writer,
    ILogger<PackageImportReportStore> logger) : IPackageImportReportStore
{
    // SQLite takes about 32,000 parameters per statement, and "Skip all" can pass more items than that.
    private const int IdBatchSize = 5000;

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public async Task ReplaceAsync(PackageImportReport report, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);

        await writer.ExecuteAsync(
            async (db, token) =>
            {
                // The matches and conflicts go with their items.
                await db.PackageImportItems.ExecuteDeleteAsync(token).ConfigureAwait(false);
                await db.PackageImports.ExecuteDeleteAsync(token).ConfigureAwait(false);
                InsertItems(db, report.Items, token);
                InsertMatches(db, report.Matches, token);
                var items = await db.MediaItems.CountAsync(token).ConfigureAwait(false);
                db.PackageImports.Add(report.Import with { Summary = report.Import.Summary with { ItemCount = items } });
                // Copies: EF writes the new numbers into the entities it adds.
                db.PackageImportConflicts.AddRange(report.Conflicts.Select(conflict => conflict with { Id = 0 }));
                await db.SaveChangesAsync(token).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
        RaiseChanged();
    }

    /// <inheritdoc />
    public Task<PackageImportOverview?> GetAsync(CancellationToken cancellationToken = default) =>
        connections.ReadAsync(
            async (db, token) =>
            {
                // One transaction, so the counts belong to the header while an import replaces the report.
                await using var snapshot = await db.BeginSnapshotAsync(token).ConfigureAwait(false);
                var import = await db.PackageImports.AsNoTracking().SingleOrDefaultAsync(token).ConfigureAwait(false);
                if (import is null)
                {
                    return null;
                }

                var items = await db.PackageImportItems
                    .GroupBy(item => new { item.Outcome, item.Kind, item.Reason, item.Decision })
                    .Select(group => new { group.Key, Count = group.Count() })
                    .ToListAsync(token)
                    .ConfigureAwait(false);
                var conflicts = await db.PackageImportConflicts
                    .GroupBy(conflict => conflict.Decision)
                    .Select(group => new { group.Key, Count = group.Count() })
                    .ToDictionaryAsync(group => group.Key, group => group.Count, token)
                    .ConfigureAwait(false);
                var returned = await db.PackageImportMatches
                    .Where(match => (match.Changes & PackageItemChangeKinds.ReturnedToReview) != 0)
                    .Select(match => match.ItemId)
                    .Distinct()
                    .CountAsync(token)
                    .ConfigureAwait(false);
                return new PackageImportOverview(
                    import,
                    [.. items.Select(group => new PackageImportItemCount(group.Key.Outcome, group.Key.Kind, group.Key.Reason, group.Key.Decision, group.Count))],
                    conflicts,
                    returned);
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<PackageImportEntry>> GetItemsAsync(
        PackageImportItemFilter filter,
        int offset,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        return connections.ReadAsync(
            async (db, token) =>
            {
                var items = Filter(db, filter);
                var ordered = filter.Tab == PackageImportTab.NeedsReview
                    ? items.OrderByDescending(item => item.Similarity).ThenBy(item => item.FolderLabel)
                    : items.OrderBy(item => item.FolderLabel);
                var page = await ordered.ThenBy(item => item.RelativePath).ThenBy(item => item.PackageItemId)
                    .Skip(offset).Take(limit)
                    .ToListAsync(token)
                    .ConfigureAwait(false);
                return await WithMatchesAsync(db, page, token).ConfigureAwait(false);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<int> CountItemsAsync(PackageImportItemFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        return connections.ReadAsync((db, token) => Filter(db, filter).CountAsync(token), cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PackageImportEntry>> GetItemsAsync(
        IReadOnlyCollection<Guid> packageItemIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packageItemIds);
        var ids = packageItemIds.Distinct().ToList();

        return connections.ReadAsync(
            async (db, token) =>
            {
                var items = new List<PackageImportItem>(ids.Count);
                foreach (var batch in ids.Chunk(IdBatchSize))
                {
                    items.AddRange(await db.PackageImportItems.AsNoTracking()
                        .Where(item => batch.Contains(item.PackageItemId))
                        .ToListAsync(token)
                        .ConfigureAwait(false));
                }

                return await WithMatchesAsync(db, items, token).ConfigureAwait(false);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PackageImportConflict>> GetConflictsAsync(CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyList<PackageImportConflict>>(
            async (db, token) => await db.PackageImportConflicts.AsNoTracking()
                .OrderBy(conflict => conflict.ItemId).ThenBy(conflict => conflict.Id)
                .ToListAsync(token)
                .ConfigureAwait(false),
            cancellationToken);

    /// <inheritdoc />
    public async Task DecideItemsAsync(
        IReadOnlyCollection<Guid> packageItemIds,
        PackageItemDecision decision,
        DateTimeOffset at,
        PackageMergeResult? merge = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packageItemIds);
        if (merge is not null && decision != PackageItemDecision.Merge)
        {
            throw new ArgumentException("Only a merge has a result.", nameof(merge));
        }

        await writer.ExecuteAsync((db, token) => DecideAsync(db, packageItemIds, decision, at, merge, token), cancellationToken).ConfigureAwait(false);
        RaiseChanged();
    }

    /// <inheritdoc />
    public async Task DecideConflictsAsync(
        IReadOnlyCollection<long> conflictIds,
        PackageConflictDecision decision,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conflictIds);

        var ids = conflictIds.Distinct().ToList();
        DateTimeOffset? decidedAt = decision == PackageConflictDecision.None ? null : at;
        await writer.ExecuteAsync(
            async (db, token) =>
            {
                // A taken value is in the library already, and the report doesn't know the value it replaced.
                foreach (var batch in ids.Chunk(IdBatchSize))
                {
                    await db.PackageImportConflicts
                        .Where(conflict => batch.Contains(conflict.Id) && conflict.Decision != PackageConflictDecision.TakeIncoming)
                        .ExecuteUpdateAsync(
                            setters => setters
                                .SetProperty(conflict => conflict.Decision, decision)
                                .SetProperty(conflict => conflict.DecidedAt, decidedAt),
                            token)
                        .ConfigureAwait(false);
                }
            },
            cancellationToken).ConfigureAwait(false);
        RaiseChanged();
    }

    /// <inheritdoc />
    public async Task ForgetBackupAsync(CancellationToken cancellationToken = default)
    {
        await writer.ExecuteAsync(
            (db, token) => db.PackageImports.ExecuteUpdateAsync(setters => setters.SetProperty(import => import.BackupFileName, (string?)null), token),
            cancellationToken).ConfigureAwait(false);
        RaiseChanged();
    }

    /// <inheritdoc />
    public Task<PackageImportItemChanges?> GetItemChangesAsync(CancellationToken cancellationToken = default) =>
        connections.ReadAsync<PackageImportItemChanges?>(
            async (db, token) =>
            {
                await using var snapshot = await db.BeginSnapshotAsync(token).ConfigureAwait(false);
                var import = await db.PackageImports.AsNoTracking().SingleOrDefaultAsync(token).ConfigureAwait(false);
                if (import is null)
                {
                    return null;
                }

                var since = import.FinishedAt;
                var edited = new HashSet<Id<MediaItem>>(await db.MediaItems
                    .Where(item => item.FavoriteChangedAt > since
                        || (item.ReviewStatus == ReviewStatus.Reviewed && item.ReviewStatusChangedAt > since)
                        || db.UserFieldValues.Any(value => value.ItemId == item.Id && value.UpdatedAt > since)
                        || db.CustomValueRows.Any(value => value.ItemId == item.Id && value.UpdatedAt > since)
                        || db.TagAssignments.Any(tag => tag.ItemId == item.Id && tag.Source == MetadataSource.User && tag.CreatedAt > since)
                        || db.TagRejections.Any(rejection => rejection.ItemId == item.Id && rejection.RejectedAt > since))
                    .Select(item => item.Id)
                    .ToListAsync(token)
                    .ConfigureAwait(false));

                // Resolving the report later merges values dated as in the package.
                edited.UnionWith(await db.PackageImportMatches
                    .Where(match => match.Changes != PackageItemChangeKinds.None
                        && db.PackageImportItems.Any(item => item.PackageItemId == match.PackageItemId
                            && item.Decision == PackageItemDecision.Merge && item.DecidedAt > since))
                    .Select(match => match.ItemId)
                    .ToListAsync(token)
                    .ConfigureAwait(false));
                edited.UnionWith(await db.PackageImportConflicts
                    .Where(conflict => conflict.Decision == PackageConflictDecision.TakeIncoming && conflict.DecidedAt > since)
                    .Select(conflict => conflict.ItemId)
                    .ToListAsync(token)
                    .ConfigureAwait(false));

                // An item added since is lost as a whole, so it isn't also an edited one.
                var addedIds = await db.MediaItems.Where(item => item.ImportedAt > since).Select(item => item.Id).ToListAsync(token).ConfigureAwait(false);
                edited.ExceptWith(addedIds);

                // A watched folder can add items while the import runs. The backup is older, so Undo loses them too; the
                // import itself adds none.
                var started = import.StartedAt;
                var addedDuringIds = await db.MediaItems
                    .Where(item => item.ImportedAt > started && item.ImportedAt <= since && item.Status != MediaItemStatus.Excluded)
                    .Select(item => item.Id)
                    .ToListAsync(token)
                    .ConfigureAwait(false);
                edited.ExceptWith(addedDuringIds);
                var analyses = await db.AnalysisRuns
                    .CountAsync(run => run.Status == AnalysisRunStatus.Completed && run.CompletedAt > since, token)
                    .ConfigureAwait(false);
                var total = await db.MediaItems.CountAsync(token).ConfigureAwait(false);
                var removed = Math.Max(0, (import.Summary.ItemCount ?? 0) - (total - addedIds.Count));
                // "Remove from library" keeps the row, marked as excluded.
                removed += await db.MediaItems
                    .CountAsync(item => item.Status == MediaItemStatus.Excluded && item.StatusChangedAt > since && item.ImportedAt <= started, token)
                    .ConfigureAwait(false);
                return new PackageImportItemChanges(edited.Count, analyses, addedIds.Count + addedDuringIds.Count, removed);
            },
            cancellationToken);

    private static IQueryable<PackageImportItem> Filter(LibraryDbContext db, PackageImportItemFilter filter)
    {
        var items = db.PackageImportItems.AsNoTracking();
        items = filter.Tab switch
        {
            PackageImportTab.Matched => items.Where(item => item.Outcome == PackageMatchOutcome.Matched
                || (item.Outcome == PackageMatchOutcome.NeedsReview && item.Decision == PackageItemDecision.Merge)),
            PackageImportTab.NeedsReview => items.Where(item => item.Outcome == PackageMatchOutcome.NeedsReview && item.Decision == PackageItemDecision.None),
            _ => items.Where(item => item.Outcome == PackageMatchOutcome.Unmatched
                || (item.Outcome == PackageMatchOutcome.NeedsReview && item.Decision == PackageItemDecision.Skip)),
        };
        if (filter.Kind is { } kind)
        {
            items = items.Where(item => item.Kind == kind);
        }

        if (filter.Reason is { } reason)
        {
            items = items.Where(item => item.Reason == reason);
        }

        if (filter.Skipped)
        {
            items = items.Where(item => item.Decision == PackageItemDecision.Skip);
        }

        if (filter.Changed is { } changed)
        {
            items = items.Where(item => changed == db.PackageImportMatches.Any(
                match => match.PackageItemId == item.PackageItemId && match.Changes != PackageItemChangeKinds.None));
        }

        return items;
    }

    private static async Task<IReadOnlyList<PackageImportEntry>> WithMatchesAsync(LibraryDbContext db, List<PackageImportItem> items, CancellationToken cancellationToken)
    {
        var found = new List<PackageImportMatch>(items.Count);
        foreach (var batch in items.Select(item => item.PackageItemId).Chunk(IdBatchSize))
        {
            found.AddRange(await db.PackageImportMatches.AsNoTracking()
                .Where(match => batch.Contains(match.PackageItemId))
                .OrderBy(match => match.Rank)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false));
        }

        var matches = found.ToLookup(match => match.PackageItemId);
        return [.. items.Select(item => new PackageImportEntry(item, [.. matches[item.PackageItemId]]))];
    }

    private static void InsertItems(LibraryDbContext db, IReadOnlyList<PackageImportItem> items, CancellationToken cancellationToken)
    {
        using var command = CreateCommand(db);
        command.CommandText =
            """
            INSERT INTO "package_import_item" ("package_item_id", "folder_label", "relative_path", "media_type", "size_bytes",
                "file_created_at", "file_modified_at", "outcome", "kind", "reason", "similarity", "decision", "decided_at")
            VALUES ($0, $1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12)
            """;
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Execute(
                command,
                Text(item.PackageItemId),
                item.FolderLabel,
                item.RelativePath,
                (int?)item.MediaType,
                item.SizeBytes,
                item.FileCreatedAt.ToUnixTimeMilliseconds(),
                item.FileModifiedAt.ToUnixTimeMilliseconds(),
                (int)item.Outcome,
                (int)item.Kind,
                (int?)item.Reason,
                item.Similarity,
                (int)item.Decision,
                item.DecidedAt?.ToUnixTimeMilliseconds());
        }
    }

    private static void InsertMatches(LibraryDbContext db, IReadOnlyList<PackageImportMatch> matches, CancellationToken cancellationToken)
    {
        using var command = CreateCommand(db);
        command.CommandText =
            """
            INSERT INTO "package_import_match" ("package_item_id", "item_id", "rank", "similarity", "changes", "fields",
                "tags_added", "collections_added")
            VALUES ($0, $1, $2, $3, $4, $5, $6, $7)
            """;
        foreach (var match in matches)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Execute(
                command,
                Text(match.PackageItemId),
                Text(match.ItemId.Value),
                match.Rank,
                match.Similarity,
                (int)match.Changes,
                DescriptiveFieldListConverter.ToJson(match.Fields),
                match.TagsAdded,
                match.CollectionsAdded);
        }
    }

    private static void UpdateMatches(LibraryDbContext db, IReadOnlyList<PackageItemChange> changes, CancellationToken cancellationToken)
    {
        using var command = CreateCommand(db);
        command.CommandText =
            """
            UPDATE "package_import_match" SET "changes" = $2, "fields" = $3, "tags_added" = $4, "collections_added" = $5
            WHERE "package_item_id" = $0 AND "item_id" = $1
            """;
        foreach (var change in changes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Execute(
                command,
                Text(change.PackageItemId),
                Text(change.TargetItemId.Value),
                (int)change.Kinds,
                DescriptiveFieldListConverter.ToJson(change.Fields),
                change.TagsAdded,
                change.CollectionsAdded);
        }
    }

    // The same text as the string conversions of the mapped IDs.
    private static string Text(Guid id) => id.ToString();

    private static SqliteCommand CreateCommand(LibraryDbContext db)
    {
        var command = ((SqliteConnection)db.Database.GetDbConnection()).CreateCommand();
        command.Transaction = (SqliteTransaction?)db.Database.CurrentTransaction?.GetDbTransaction();
        return command;
    }

    private static void Execute(SqliteCommand command, params ReadOnlySpan<object?> values)
    {
        if (command.Parameters.Count == 0)
        {
            for (var i = 0; i < values.Length; i++)
            {
                command.Parameters.Add(new SqliteParameter { ParameterName = "$" + i.ToString(CultureInfo.InvariantCulture) });
            }
        }

        for (var i = 0; i < values.Length; i++)
        {
            command.Parameters[i].Value = values[i] ?? DBNull.Value;
        }

        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Stores a decision as part of a write that is running, such as the merge it is about. The caller raises
    /// <see cref="Changed"/> after the commit.
    /// </summary>
    /// <param name="db">The write's context.</param>
    /// <param name="packageItemIds">The package items.</param>
    /// <param name="decision">The decision.</param>
    /// <param name="at">When it was made.</param>
    /// <param name="merge">What merging the items did, or <c>null</c>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when it's stored in the transaction.</returns>
    internal static async Task DecideAsync(
        LibraryDbContext db,
        IReadOnlyCollection<Guid> packageItemIds,
        PackageItemDecision decision,
        DateTimeOffset at,
        PackageMergeResult? merge,
        CancellationToken cancellationToken)
    {
        var ids = packageItemIds.Distinct().ToList();
        DateTimeOffset? decidedAt = decision == PackageItemDecision.None ? null : at;

        // A merged item stays merged: its data is in the library already, and repeating the merge must not
        // overwrite its changes or add its conflicts again.
        var decided = new HashSet<Guid>();
        foreach (var batch in ids.Chunk(IdBatchSize))
        {
            var open = await db.PackageImportItems
                .Where(item => batch.Contains(item.PackageItemId)
                    && item.Outcome == PackageMatchOutcome.NeedsReview
                    && item.Decision != PackageItemDecision.Merge)
                .Select(item => item.PackageItemId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            await db.PackageImportItems
                .Where(item => open.Contains(item.PackageItemId))
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(item => item.Decision, decision)
                        .SetProperty(item => item.DecidedAt, decidedAt),
                    cancellationToken)
                .ConfigureAwait(false);
            decided.UnionWith(open);
        }

        if (merge is null)
        {
            return;
        }

        UpdateMatches(db, [.. merge.Changes.Where(change => decided.Contains(change.PackageItemId))], cancellationToken);
        db.PackageImportConflicts.AddRange(merge.Conflicts.Where(conflict => decided.Contains(conflict.PackageItemId)).Select(PackageImportConflict.From));
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    // Listeners are told after the commit, so a failing one must not look like a failed write.
    internal void RaiseChanged()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not OperationCanceledException)
        {
            LogListenerFailed(exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A listener of the metadata import report failed")]
    private partial void LogListenerFailed(Exception exception);
}
