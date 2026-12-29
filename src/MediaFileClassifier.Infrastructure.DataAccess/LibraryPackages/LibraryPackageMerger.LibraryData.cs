using System.Text.RegularExpressions;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using Microsoft.EntityFrameworkCore;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

/// <content>
/// Collections with their memberships, and saved searches. They come after the items, whose matches they refer to.
/// </content>
internal sealed partial class LibraryPackageMerger
{
    [GeneratedRegex(@" \(imported( \d+)?\)$", RegexOptions.CultureInvariant)]
    private static partial Regex ImportedSuffix();

    private sealed partial class Merge
    {
        private readonly Dictionary<Guid, Id<Collection>> collectionMap = [];
        private PackageLibraryDataResult libraryData = new();

        public async Task MergeLibraryDataAsync(CancellationToken cancellationToken)
        {
            await MergeCollectionsAsync(cancellationToken).ConfigureAwait(false);
            if (options.IncludeLibraryData)
            {
                await MergeSavedSearchesAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task MergeCollectionsAsync(CancellationToken cancellationToken)
        {
            var incoming = rows.ReadCollections().ToDictionary(collection => collection.Id);
            var memberships = rows.ReadMemberships(mergedItems.ContainsKey);
            var wanted = options.IncludeLibraryData ? [.. incoming.Keys] : memberships.Select(membership => membership.CollectionId).ToHashSet();
            if (wanted.Count == 0)
            {
                return;
            }

            var own = await db.Collections.ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var id in wanted.Order())
            {
                MapCollection(id, incoming, own, []);
            }

            foreach (var collection in incoming.Values.Where(collection => collectionMap.ContainsKey(collection.Id)))
            {
                var target = own.First(candidate => candidate.Id == collectionMap[collection.Id]);
                if (target.CoverItemId is null && target.CoverFile is null
                    && collection.CoverItemId is { } cover && mergedItems.TryGetValue(cover, out var covers))
                {
                    target.SetCoverItem(covers[0]);
                }
            }

            Commit.Collections |= db.ChangeTracker.HasChanges();
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            db.ChangeTracker.Clear();

            foreach (var group in memberships.Where(membership => collectionMap.ContainsKey(membership.CollectionId)).GroupBy(membership => collectionMap[membership.CollectionId]))
            {
                await MergeMembershipsAsync(group.Key, [.. group], cancellationToken).ConfigureAwait(false);
            }
        }

        // By ID, then by name among the children of its mapped parent (DNEW-4), else a new collection there. A collection
        // the package has by ID is another one, whatever its name, so it isn't matched by name (DNEW-10). Parents
        // go first; the path guards against a loop in a damaged package.
        private void MapCollection(Guid id, Dictionary<Guid, PackageCollection> incoming, List<Collection> own, HashSet<Guid> path)
        {
            if (collectionMap.ContainsKey(id) || !incoming.TryGetValue(id, out var collection) || !path.Add(id))
            {
                return;
            }

            Id<Collection>? parent = null;
            if (collection.ParentId is { } parentId)
            {
                MapCollection(parentId, incoming, own, path);
                parent = collectionMap.TryGetValue(parentId, out var mapped) ? mapped : null;
            }

            if (own.FirstOrDefault(candidate => candidate.Id.Value == id) is { } same)
            {
                collectionMap[id] = same.Id;
                libraryData = libraryData with
                {
                    CollectionsMatched = libraryData.CollectionsMatched + 1,
                    CollectionsKeptName = libraryData.CollectionsKeptName + (Collection.IsSameName(same.Name, collection.Name) || IsImportedName(same.Name, collection.Name) ? 0 : 1),
                };
            }
            else if (own.FirstOrDefault(candidate => candidate.ParentId == parent && !incoming.ContainsKey(candidate.Id.Value)
                && Collection.IsSameName(candidate.Name, collection.Name)) is { } named)
            {
                collectionMap[id] = named.Id;
                libraryData = libraryData with { CollectionsMatched = libraryData.CollectionsMatched + 1 };
            }
            else
            {
                var name = FindFreeName(
                    collection.Name,
                    Collection.MaxNameLength,
                    other => own.Exists(candidate => candidate.ParentId == parent && Collection.IsSameName(candidate.Name, other)));
                var added = new Collection(new Id<Collection>(id), name, parent, collection.CreatedAt, null, collection.IncludeSubCollections);
                own.Add(added);
                db.Collections.Add(added);
                collectionMap[id] = added.Id;
                libraryData = libraryData with { CollectionsAdded = libraryData.CollectionsAdded + 1 };
            }
        }

        // The union, in the package's manual order after the library's own members.
        private async Task MergeMembershipsAsync(Id<Collection> collectionId, List<PackageMembership> incoming, CancellationToken cancellationToken)
        {
            var existing = await db.CollectionMemberships.AsNoTracking().Where(membership => membership.CollectionId == collectionId)
                .Select(membership => new { membership.ItemId, membership.Position })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var members = existing.Select(membership => membership.ItemId).ToHashSet();
            var position = existing.Count == 0 ? 0 : existing.Max(membership => membership.Position) + ManualOrder.Step;
            var changesByItem = ChangesByPackageItem;
            foreach (var membership in incoming)
            {
                foreach (var target in mergedItems[membership.ItemId].Where(members.Add))
                {
                    db.CollectionMemberships.Add(new CollectionMembership(collectionId, target, membership.AddedAt, position));
                    position += ManualOrder.Step;
                    var change = changesByItem[membership.ItemId].First(candidate => candidate.Pair.TargetItemId == target);
                    change.CollectionsAdded++;
                    change.Add(true, PackageItemChangeKinds.Collections);
                    Commit.Collections = true;
                }
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            db.ChangeTracker.Clear();
        }

        private ILookup<Guid, ItemChange> ChangesByPackageItem => changesByPackageItem ??= changes.ToLookup(change => change.Pair.PackageItemId);

        private ILookup<Guid, ItemChange>? changesByPackageItem;

        private async Task MergeSavedSearchesAsync(CancellationToken cancellationToken)
        {
            var incoming = rows.ReadSavedSearches(ref skipped);
            if (incoming.Count == 0)
            {
                return;
            }

            var own = await db.SavedSearches.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
            var ids = collectionMap.ToDictionary(pair => pair.Key, pair => pair.Value.Value);
            foreach (var (field, mapped) in fieldMap)
            {
                ids[field.Value] = mapped.Id.Value;
                foreach (var (choice, target) in mapped.Choices)
                {
                    ids[choice.Value] = target.Value;
                }
            }

            foreach (var search in incoming)
            {
                List<Id<MediaItem>> similar =
                    [.. search.SimilarItemIds.SelectMany(id => mergedItems.TryGetValue(id, out var targets) ? targets : []).Distinct()];
                var same = own.Find(candidate => candidate.Id.Value == search.Id);
                if (search.Kind == SavedSearchKind.Similar && similar.Count == 0)
                {
                    // Only its unmatched items are missing: the library's own version of the search stays (DNEW-7).
                    libraryData = libraryData with { SavedSearchesSkipped = libraryData.SavedSearchesSkipped + (same is null ? 1 : 0) };
                    continue;
                }

                var filters = search.FiltersJson is { } json ? options.MapFilters(json, ids) : new PackageFilterMapping(null, 0);

                // An order by a field that didn't come along, e.g. because it was deleted, is the default one: relevance for a
                // search, the newest items first for filters alone, which have no relevance.
                var sortField = search.SortFieldId is { } id && fieldMap.TryGetValue(id, out var field) ? field.Id : (Id<CustomField>?)null;
                var hasSort = search.Sort != SortMode.CustomField || sortField is not null;
                var defaultSort = search.Kind == SavedSearchKind.Text && string.IsNullOrWhiteSpace(search.Text) ? SortMode.Date : SortMode.Relevance;
                var query = SavedSearchQuery.FromStored(
                    search.Kind,
                    search.Text,
                    filters.FiltersJson,
                    hasSort ? search.Sort : defaultSort,
                    !hasSort || search.SortDescending,
                    similar,
                    search.SimilarName,
                    search.ImageName,
                    search.ImageEmbedding is { } vector ? HalfVectorConverter.FromBytes(vector) : null,
                    search.ImageModelId is { } model ? await MapModelAsync(model, cancellationToken).ConfigureAwait(false) : null,
                    search.ImageCopy).WithSortField(sortField);
                if (same is not null)
                {
                    if (!IsSameSearch(same, search.Name, query, search.SortFieldId))
                    {
                        libraryData = libraryData with { SavedSearchesKept = libraryData.SavedSearchesKept + 1 };
                    }

                    continue;
                }

                var name = FindFreeName(search.Name, SavedSearch.MaxNameLength, other => own.Exists(candidate => SavedSearch.IsSameName(candidate.Name, other)));
                var added = new SavedSearch(new Id<SavedSearch>(search.Id), name, query, search.CreatedAt, search.UpdatedAt);
                own.Add(added);
                db.SavedSearches.Add(added);
                Commit.SavedSearches = true;
                libraryData = libraryData with
                {
                    SavedSearchesAdded = libraryData.SavedSearchesAdded + 1,
                    SavedSearchesRenamed = libraryData.SavedSearchesRenamed + (SavedSearch.IsSameName(name, search.Name) ? 0 : 1),
                    SavedSearchesWithDroppedFilters = libraryData.SavedSearchesWithDroppedFilters + (filters.Dropped > 0 ? 1 : 0),
                };
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            db.ChangeTracker.Clear();
        }

        // Compared as the package stores them: half-precision picture vectors, and picture names without a path. A name
        // that an earlier import changed to "… (imported)" is the same, and so is the order by a field that is deleted here.
        private static bool IsSameSearch(SavedSearch own, string incomingName, SavedSearchQuery incoming, Id<CustomField>? incomingField)
        {
            var query = own.Query;
            return (SavedSearch.IsSameName(own.Name, incomingName) || IsImportedName(own.Name, incomingName))
                && query.Kind == incoming.Kind
                && query.Text == incoming.Text
                && query.FiltersJson == incoming.FiltersJson
                && ((query.Sort == incoming.Sort && query.SortDescending == incoming.SortDescending && query.SortFieldId == incoming.SortFieldId)
                    || (incoming.SortFieldId is null && query.SortFieldId is { } field && field == incomingField))
                && query.SimilarItemIds.ToHashSet().SetEquals(incoming.SimilarItemIds)
                && query.SimilarName == incoming.SimilarName
                && FileName(query.ImageName) == FileName(incoming.ImageName)
                && query.ImageModelId == incoming.ImageModelId
                && Half(query.ImageEmbedding).AsSpan().SequenceEqual(Half(incoming.ImageEmbedding))
                && (query.ImageCopy ?? default).Span.SequenceEqual((incoming.ImageCopy ?? default).Span);
        }

        // Whether an earlier import made the library's name from the package's, which it may have shortened.
        private static bool IsImportedName(string own, string incoming)
        {
            var stem = ImportedSuffix().Replace(own, string.Empty);
            return stem.Length < own.Length && incoming.Trim().StartsWith(stem, StringComparison.OrdinalIgnoreCase);
        }

        private static string? FileName(string? name) => name is null ? null : Path.GetFileName(name.Replace('\\', '/'));

        private static byte[] Half(ReadOnlyMemory<float>? vector) => vector is { } values ? HalfVectorConverter.ToBytes(values) : [];

        // The package's name, or "{name} (imported)", "{name} (imported 2)" and so on when it's in use (DNEW-5).
        private static string FindFreeName(string name, int maxLength, Predicate<string> isTaken)
        {
            for (var number = 0; ; number++)
            {
                var candidate = NumberedName(name, maxLength, number);
                if (!isTaken(candidate))
                {
                    return candidate;
                }
            }
        }

        private static string NumberedName(string name, int maxLength, int number)
        {
            var trimmed = name.Trim();
            var suffix = number switch
            {
                0 => string.Empty,
                1 => " (imported)",
                _ => $" (imported {number})",
            };
            var length = Math.Min(trimmed.Length, maxLength - suffix.Length);
            if (length < trimmed.Length && char.IsHighSurrogate(trimmed[length - 1]))
            {
                length--;
            }

            return trimmed[..length].TrimEnd() + suffix;
        }
    }
}
