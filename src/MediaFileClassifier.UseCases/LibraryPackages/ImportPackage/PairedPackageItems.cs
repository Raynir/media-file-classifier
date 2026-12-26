using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

namespace MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;

/// <summary>
/// Sends what a package has for a RAW file hidden behind its picture to the picture (MFC-675).
/// </summary>
internal static class PairedPackageItems
{
    /// <summary>
    /// Replaces hidden files among the matches by their pictures, so the merge and the report are about what the user sees.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="matches">The matches.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The matches, and the pairs of package item and picture that replaced a hidden file.</returns>
    public static async Task<(PackageMatchResult Matches, IReadOnlySet<(Guid PackageItemId, Id<MediaItem> PictureId)> Redirected)> RedirectAsync(
        IOpenLibrary library,
        PackageMatchResult matches,
        CancellationToken cancellationToken)
    {
        var redirected = new HashSet<(Guid PackageItemId, Id<MediaItem> PictureId)>();
        List<Id<MediaItem>> ids = [.. matches.Items.SelectMany(match => match.Candidates).Select(candidate => candidate.ItemId).Distinct()];
        var mains = await library.Pairs.GetMainItemsAsync(ids, cancellationToken).ConfigureAwait(false);
        if (mains.Count == 0)
        {
            return (matches, redirected);
        }

        var pictures = (await library.Items.GetByIdsAsync([.. mains.Values.Distinct()], cancellationToken).ConfigureAwait(false)).ToDictionary(item => item.Id);
        List<PackageItemMatch> items = [];
        foreach (var match in matches.Items)
        {
            var candidates = new List<PackageMatchCandidate>();
            foreach (var candidate in match.Candidates)
            {
                var shown = candidate;
                if (mains.TryGetValue(candidate.ItemId, out var main) && pictures.TryGetValue(main, out var picture))
                {
                    if (match.Candidates.Any(other => other.ItemId == main))
                    {
                        continue;
                    }

                    shown = candidate with { ItemId = main, FolderId = picture.FolderId, Path = picture.Path };
                    redirected.Add((match.Item.Id, main));
                }

                if (candidates.All(other => other.ItemId != shown.ItemId))
                {
                    candidates.Add(shown);
                }
            }

            items.Add(match with { Candidates = candidates });
        }

        return (new PackageMatchResult(items, matches.Folders), redirected);
    }

    /// <summary>
    /// Puts the package items of hidden files after the others, and lets those that aren't the first of their picture only add
    /// what is missing: a package from a library with pairs has outdated values for the hidden file.
    /// </summary>
    /// <param name="pairs">The pairs to merge.</param>
    /// <param name="isRedirected">Whether a pair replaced a hidden file by its picture.</param>
    /// <returns>The pairs in the order to merge.</returns>
    public static IReadOnlyList<PackageMergePair> Order(IReadOnlyCollection<PackageMergePair> pairs, Func<PackageMergePair, bool> isRedirected)
    {
        var ofHidden = pairs.ToLookup(isRedirected);
        List<PackageMergePair> ordered = [.. ofHidden[false]];
        var targets = ordered.Select(pair => pair.TargetItemId).ToHashSet();
        var direct = ordered.Select(pair => (pair.PackageItemId, pair.TargetItemId)).ToHashSet();
        ordered.AddRange(ofHidden[true].Where(pair => direct.Add((pair.PackageItemId, pair.TargetItemId))).Select(pair => pair with { IsOfHiddenFile = true, FillsOnly = !targets.Add(pair.TargetItemId) }));
        return ordered;
    }
}
