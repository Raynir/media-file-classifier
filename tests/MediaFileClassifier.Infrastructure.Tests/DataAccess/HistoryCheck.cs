using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.Repositories;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Checks that the edit history of a library accounts for everything its items show (MFC-527): the last logged change
/// of each field and tag left it as it is now, and what was never logged is either empty or came with the item's first
/// analysis or import. <see cref="LibraryTestBed"/> checks this at the end of every test, so a new write path that
/// doesn't log fails the tests that use it.
/// </summary>
internal static class HistoryCheck
{
    /// <summary>
    /// Lists what the history doesn't account for.
    /// </summary>
    /// <param name="databasePath">The library's database.</param>
    /// <param name="isPruned">Whether the test pruned the history, so that values can be older than their last change.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>One line per gap; none if the history is complete.</returns>
    public static async Task<IReadOnlyList<string>> FindGapsAsync(string databasePath, bool isPruned, CancellationToken cancellationToken)
    {
        await using var db = await new LibraryConnectionFactory(databasePath).CreateContextAsync(cancellationToken: cancellationToken);
        if (!(await db.Database.GetAppliedMigrationsAsync(cancellationToken)).Any())
        {
            return []; // The test put something else in the database's place.
        }

        if (await db.Libraries.AsNoTracking().AnyAsync(library => library.HistoryStartedAt != library.CreatedAt, cancellationToken))
        {
            return []; // Upgraded from a version without a history, so what was there before isn't in it.
        }

        var ids = await db.MediaItems.AsNoTracking().Where(item => item.Status != MediaItemStatus.Excluded).Select(item => item.Id).ToListAsync(cancellationToken);
        var imports = (await db.MetadataLogOperations.AsNoTracking().Where(operation => operation.Kind == MetadataOperationKind.Import)
            .Select(operation => operation.Id).ToListAsync(cancellationToken)).ToHashSet();
        List<string> gaps = [];
        foreach (var chunk in ids.Chunk(500))
        {
            var changes = (await db.MetadataLogChanges.AsNoTracking().Where(change => chunk.Contains(change.ItemId) && db.MetadataLogOperations.Any(operation => operation.Id == change.OperationRowId)).OrderBy(change => change.Id)
                .ToListAsync(cancellationToken)).ToLookup(change => change.ItemId);
            foreach (var metadata in (await ItemMetadataRepository.LoadManyAsync(db, chunk, cancellationToken)).Values)
            {
                var shown = MetadataSnapshot.Of(metadata);
                var logged = changes[metadata.ItemId].GroupBy(change => change.Key).ToDictionary(group => group.Key, group => group.Last());
                gaps.AddRange(logged.Values
                    .Where(change => change.Key != MetadataKey.FirstValues && shown[change.Key].Fingerprint != change.NewFingerprint)
                    .Select(change => $"{metadata.ItemId} {change.Key} is {shown[change.Key]}, not as its last change left it"));

                // What came with a first analysis or import isn't logged value by value. An analysis brings no user values,
                // though.
                var first = changes[metadata.ItemId].Where(change => change.Key == MetadataKey.FirstValues).Select(change => change.OperationRowId).ToList();
                if (!isPruned && !first.Exists(imports.Contains))
                {
                    gaps.AddRange(MetadataSnapshot.Of(new Domain.Metadata.ItemMetadata(metadata.ItemId)).ChangesTo(shown)
                        .Where(change => !logged.ContainsKey(change.Key)
                            && (first.Count == 0 || change.After.Source is not (MetadataChangeSource.AI or MetadataChangeSource.Technical)))
                        .Select(change => $"{metadata.ItemId} {change.Key} is {change.After}, which was never logged"));
                }
            }
        }

        return gaps;
    }
}
