using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Matching;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;

namespace MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;

/// <summary>
/// Matches a package's items to the items of the open library (E07-S09-T02): by ID first, then with the file matching
/// service (D076, D121), leaving out items the user removed. It reads only; the merge (T03) writes.
/// </summary>
/// <param name="matchers">Creates the file matcher.</param>
public sealed class PackageItemMatcher(IFileMatcherFactory matchers)
{
    /// <summary>
    /// How many package items are matched per round of library lookups.
    /// </summary>
    internal const int BatchSize = 500;

    private const int PerceptualHashBits = 64;

    /// <summary>
    /// Matches every item of a package and maps its folders. Enumerating the package reads synchronously, so run it off
    /// the UI thread.
    /// </summary>
    /// <param name="library">The library to import into.</param>
    /// <param name="package">The opened package.</param>
    /// <param name="progress">Gets the number of items matched so far, after each batch.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result.</returns>
    public async Task<PackageMatchResult> MatchAsync(
        IOpenLibrary library,
        IOpenedLibraryPackage package,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(package);

        var packageFolders = await package.ReadFoldersAsync(cancellationToken).ConfigureAwait(false);
        var libraryFolders = await library.Folders.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var matcher = await matchers.CreateAsync(library.Items, new FileMatcherOptions(SkipExcluded: true), cancellationToken).ConfigureAwait(false);

        var matches = new List<PackageItemMatch>();
        var votes = new FolderVotes();
        var batch = new List<PackageItem>(BatchSize);
        await foreach (var item in package.ReadItemsAsync(cancellationToken).ConfigureAwait(false))
        {
            batch.Add(item);
            if (batch.Count == BatchSize)
            {
                await MatchBatchAsync(library.Items, matcher, batch, matches, votes, cancellationToken).ConfigureAwait(false);
                progress?.Report(matches.Count);
            }
        }

        if (batch.Count > 0)
        {
            await MatchBatchAsync(library.Items, matcher, batch, matches, votes, cancellationToken).ConfigureAwait(false);
            progress?.Report(matches.Count);
        }

        var folders = MapFolders(packageFolders, libraryFolders, votes);
        for (var i = 0; i < matches.Count; i++)
        {
            if (matches[i].Outcome == PackageMatchOutcome.Unmatched)
            {
                var inLibrary = folders.Find(matches[i].Item.FolderId)?.TargetFolderId is not null;
                matches[i] = matches[i] with { Reason = inLibrary ? PackageUnmatchedReason.NotFound : PackageUnmatchedReason.FolderNotInLibrary };
            }
        }

        return new PackageMatchResult(matches, folders);
    }

    /// <summary>
    /// Works out how a package item's path sits in a library item's path: the library folder is the package folder's
    /// parent (a prefix to add), its subfolder (a prefix to strip), or the same folder.
    /// </summary>
    /// <param name="packagePath">The package item's path.</param>
    /// <param name="libraryPath">The library item's path.</param>
    /// <returns>The prefixes, or <see langword="null"/> when one path doesn't end with the other (a renamed file).</returns>
    internal static (string Strip, string Add)? Offset(string packagePath, string libraryPath)
    {
        var package = packagePath.Split('/');
        var target = libraryPath.Split('/');
        var shorter = Math.Min(package.Length, target.Length);
        for (var i = 1; i <= shorter; i++)
        {
            if (!string.Equals(package[^i], target[^i], StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        return (string.Join('/', package[..^shorter]), string.Join('/', target[..^shorter]));
    }

    private static async Task MatchBatchAsync(
        IMediaItemRepository items,
        IFileMatcher matcher,
        List<PackageItem> batch,
        List<PackageItemMatch> matches,
        FolderVotes votes,
        CancellationToken cancellationToken)
    {
        // Same ID first (D076); a removed item isn't a candidate.
        var ids = batch.Where(item => item.MediaType is not null).Select(item => new Id<MediaItem>(item.Id)).ToList();
        var sameId = (await items.GetPathsAsync(ids, cancellationToken).ConfigureAwait(false))
            .Where(path => path.Status != MediaItemStatus.Excluded)
            .ToDictionary(path => path.Id);

        var found = new List<(PackageItem Item, FileMatch Match)>(batch.Count);
        foreach (var item in batch)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var facts = item.ToFileFacts();
            var match = facts is null || sameId.ContainsKey(new Id<MediaItem>(item.Id))
                ? FileMatch.None
                : await matcher.MatchAsync(facts, cancellationToken).ConfigureAwait(false);
            found.Add((item, match));
        }

        var candidateIds = found.SelectMany(entry => entry.Match.Items).Select(matched => matched.ItemId).Distinct().ToList();
        var paths = candidateIds.Count == 0
            ? []
            : (await items.GetPathsAsync(candidateIds, cancellationToken).ConfigureAwait(false)).ToDictionary(path => path.Id);

        foreach (var (item, match) in found)
        {
            var result = sameId.TryGetValue(new Id<MediaItem>(item.Id), out var self)
                ? new PackageItemMatch(item, PackageMatchKind.SameId, [new PackageMatchCandidate(self.Id, self.FolderId, self.Path)])
                : ToMatch(item, match, paths);
            if (result.Outcome == PackageMatchOutcome.Matched)
            {
                foreach (var candidate in result.Candidates)
                {
                    votes.Add(item, candidate);
                }
            }

            matches.Add(result);
        }

        batch.Clear();
    }

    private static PackageItemMatch ToMatch(PackageItem item, FileMatch match, Dictionary<Id<MediaItem>, MediaItemPath> paths)
    {
        // An item deleted since the matcher found it is dropped.
        var candidates = match.Items
            .Where(matched => paths.ContainsKey(matched.ItemId))
            .Select(matched =>
            {
                var path = paths[matched.ItemId];
                return new PackageMatchCandidate(matched.ItemId, path.FolderId, path.Path, matched.Distance is { } distance ? Similarity(distance) : null);
            })
            .OrderByDescending(candidate => candidate.Similarity ?? 0)
            .ThenBy(candidate => candidate.Path.Value, StringComparer.OrdinalIgnoreCase)
            .ThenBy(candidate => candidate.ItemId.Value)
            .ToList();
        var kind = candidates.Count == 0
            ? PackageMatchKind.None
            : match.Type switch
            {
                FileMatchType.ContentHash => PackageMatchKind.ContentHash,
                FileMatchType.Fingerprint => PackageMatchKind.Fingerprint,
                FileMatchType.Perceptual => PackageMatchKind.LookAlike,
                FileMatchType.FileNameAndMetadata => PackageMatchKind.NameAndMetadata,
                _ => PackageMatchKind.None,
            };
        return new PackageItemMatch(item, kind, kind == PackageMatchKind.None ? [] : candidates);
    }

    private static int Similarity(int distance) => Math.Max(0, PerceptualHashBits - distance) * 100 / PerceptualHashBits;

    private static PackageFolderMap MapFolders(IReadOnlyList<PackageFolder> packageFolders, IReadOnlyList<IndexedFolder> libraryFolders, FolderVotes votes)
    {
        var mappings = new List<PackageFolderMapping>(packageFolders.Count);
        foreach (var folder in packageFolders)
        {
            if (libraryFolders.FirstOrDefault(candidate => candidate.Id.Value == folder.Id) is { } same)
            {
                mappings.Add(new PackageFolderMapping(folder, same.Id, PackageFolderMappingSource.SameId));
            }
            else if (votes.Winner(folder.Id) is var (target, strip, add))
            {
                mappings.Add(new PackageFolderMapping(folder, target, PackageFolderMappingSource.Items, strip, add));
            }
            else if (libraryFolders.Where(candidate => string.Equals(LastName(candidate.DisplayPath), folder.Label, StringComparison.OrdinalIgnoreCase)).ToList() is [var named])
            {
                mappings.Add(new PackageFolderMapping(folder, named.Id, PackageFolderMappingSource.Name));
            }
            else
            {
                mappings.Add(new PackageFolderMapping(folder, null, PackageFolderMappingSource.None));
            }
        }

        return new PackageFolderMap(mappings);
    }

    // The writer's label rule: the last segment of the display path.
    private static string LastName(string displayPath) =>
        displayPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries) is [.., var last] ? last : string.Empty;

    /// <summary>
    /// Counts, per package folder, the library folders its automatically matched items are in, and the path offsets.
    /// </summary>
    private sealed class FolderVotes
    {
        private readonly Dictionary<Guid, Dictionary<Id<IndexedFolder>, Tally>> byFolder = [];

        public void Add(PackageItem item, PackageMatchCandidate candidate)
        {
            if (!byFolder.TryGetValue(item.FolderId, out var targets))
            {
                byFolder[item.FolderId] = targets = [];
            }

            if (!targets.TryGetValue(candidate.FolderId, out var tally))
            {
                targets[candidate.FolderId] = tally = new Tally();
            }

            tally.Count++;
            if (Offset(item.RelativePath, candidate.Path.Value) is { } offset)
            {
                tally.Offsets[offset] = tally.Offsets.GetValueOrDefault(offset) + 1;
            }
        }

        /// <summary>
        /// Gets the library folder that holds most of the folder's matched items, with its most common offset; none on
        /// a tie, so the name rule decides.
        /// </summary>
        public (Id<IndexedFolder> Target, string Strip, string Add)? Winner(Guid packageFolderId)
        {
            if (!byFolder.TryGetValue(packageFolderId, out var targets))
            {
                return null;
            }

            var ranked = targets.OrderByDescending(pair => pair.Value.Count).ToList();
            if (ranked.Count > 1 && ranked[0].Value.Count == ranked[1].Value.Count)
            {
                return null;
            }

            var (target, tally) = ranked[0];
            var offset = tally.Offsets
                .OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key.Strip.Length + pair.Key.Add.Length)
                .ThenBy(pair => pair.Key.Strip + "|" + pair.Key.Add, StringComparer.Ordinal)
                .Select(pair => pair.Key)
                .FirstOrDefault((Strip: string.Empty, Add: string.Empty));
            return (target, offset.Strip, offset.Add);
        }
    }

    private sealed class Tally
    {
        public int Count { get; set; }

        public Dictionary<(string Strip, string Add), int> Offsets { get; } = [];
    }
}
