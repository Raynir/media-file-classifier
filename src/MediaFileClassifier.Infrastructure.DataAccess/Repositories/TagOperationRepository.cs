using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// Stores the tag operations in <c>tag_operation</c>.
/// </summary>
/// <param name="connections">Library connections.</param>
/// <param name="writer">Library writer.</param>
/// <param name="rules">The tag rules, which tell their listeners when an operation changed them.</param>
internal sealed class TagOperationRepository(LibraryConnectionFactory connections, LibraryWriter writer, TagRuleRepository rules) : ITagOperationRepository
{
    /// <inheritdoc />
    public Task<IReadOnlyList<TagOperation>> GetAsync(int offset, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        return connections.ReadAsync<IReadOnlyList<TagOperation>>(
            async (db, token) => await db.TagOperations.AsNoTracking().OrderByDescending(operation => operation.Id).Skip(offset).Take(limit)
                .ToListAsync(token).ConfigureAwait(false),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<TagOperation>> GetActiveAsync(CancellationToken cancellationToken = default) =>
        connections.ReadAsync<IReadOnlyList<TagOperation>>(
            async (db, token) => await db.TagOperations.AsNoTracking()
                .Where(operation => operation.Waiting != null || operation.State == TagOperationState.Running || operation.State == TagOperationState.Undoing)
                .OrderBy(operation => operation.Waiting != null).ThenBy(operation => operation.ChangedAt).ThenBy(operation => operation.Id)
                .ToListAsync(token).ConfigureAwait(false),
            cancellationToken);

    /// <inheritdoc />
    public Task<TagOperation?> FindAsync(Id<MetadataOperation> id, CancellationToken cancellationToken = default) =>
        connections.ReadAsync((db, token) => FindAsync(db, id, token), cancellationToken);

    /// <inheritdoc />
    public Task AddAsync(TagOperation operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        return writer.ExecuteAsync(
            async (db, token) =>
            {
                db.TagOperations.Add(operation);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<TagOperation?> UpdateAsync(
        Id<MetadataOperation> id,
        Func<TagOperation, TagRuleSet, (TagOperation Operation, TagRuleSet Rules)?> change,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);

        var (updated, changedRules) = await writer.ExecuteAsync<(TagOperation?, bool)>(
            async (db, token) =>
            {
                if (await FindAsync(db, id, token).ConfigureAwait(false) is not { } stored
                    || change(stored, await TagRuleRepository.LoadAsync(db, token).ConfigureAwait(false)) is not { } next)
                {
                    return (null, false);
                }

                var changes = await TagRuleRepository.UpdateAsync(db, _ => next.Rules, token).ConfigureAwait(false);
                db.TagOperations.Update(next.Operation);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return (next.Operation, changes.Count > 0);
            },
            cancellationToken).ConfigureAwait(false);
        if (changedRules)
        {
            rules.RaiseChanged();
        }

        return updated;
    }

    /// <inheritdoc />
    public async Task<bool> RemoveNewAsync(Id<MetadataOperation> id, CancellationToken cancellationToken = default) =>
        await writer.ExecuteAsync(
            (db, token) => db.TagOperations.Where(operation => operation.OperationId == id && operation.State == TagOperationState.New).ExecuteDeleteAsync(token),
            cancellationToken).ConfigureAwait(false) > 0;

    /// <inheritdoc />
    public Task<IReadOnlyList<TagOperationItem>> GetItemsAsync(TagOperation operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        // The same assignments as ItemMetadata.ReplaceTags and DeleteTags change; the item rules are theirs.
        var parameters = operation.Sources.Select(TagKeyGenerator.KeyOf).Distinct().Select((key, index) => new SqliteParameter($"$tag{index}", key)).ToList();
        var names = string.Join(", ", parameters.Select(parameter => parameter.ParameterName));
        var changes = $"""a."tag_key" IN ({names})""";
        if (operation.Target is { } target)
        {
            parameters.Add(new SqliteParameter("$target", target.Value));
            changes += """
                 AND a."tag" <> $target
                AND NOT EXISTS (SELECT 1 FROM "tag_rejection" t WHERE t."item_id" = a."item_id" AND t."tag_key" = a."tag_key")
                """;
        }

        var sql = $"""
            SELECT a."item_id" AS "ItemId", max(CASE WHEN {TagRepository.ShownSql} THEN 1 ELSE 0 END) AS "Shown"
            FROM "tag_assignment" a
            JOIN "media_item" m ON m."id" = a."item_id"
            WHERE {changes}
            GROUP BY a."item_id"
            """;
        return connections.ReadAsync<IReadOnlyList<TagOperationItem>>(
            async (db, token) =>
            {
                var items = await db.Database.SqlQueryRaw<ItemRow>(sql, [.. parameters]).ToListAsync(token).ConfigureAwait(false);
                return [.. items.Select(item => new TagOperationItem(Id<MediaItem>.Parse(item.ItemId), item.Shown != 0))];
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<string?> FindWrittenFormAsync(TagName tag, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tag);

        var key = TagKeyGenerator.KeyOf(tag);
        return connections.ReadAsync(
            (db, token) => db.TagAssignments.AsNoTracking()
                .Where(assignment => EF.Property<string>(assignment, TagKeyGenerator.Property) == key && assignment.OtherForm != null && !assignment.IsOtherFormDerived)
                .GroupBy(assignment => assignment.OtherForm)
                .OrderByDescending(form => form.Count()).ThenBy(form => form.Key)
                .Select(form => form.Key)
                .FirstOrDefaultAsync(token),
            cancellationToken);
    }

    private static Task<TagOperation?> FindAsync(LibraryDbContext db, Id<MetadataOperation> id, CancellationToken cancellationToken) =>
        db.TagOperations.AsNoTracking().SingleOrDefaultAsync(operation => operation.OperationId == id, cancellationToken);

    private sealed record ItemRow(string ItemId, long Shown);
}
