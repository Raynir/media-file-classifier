using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

namespace MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;

/// <summary>
/// Splits the confirmed matches into parts that can each be merged and stored on their own (MFC-1202).
/// </summary>
internal static class PackageMergeParts
{
    /// <summary>
    /// Splits the pairs, keeping their order within what belongs together. All pairs of a package item are in one part,
    /// because its decision is stored once. So are all package items of a library item: one can only fill up what the others
    /// leave (<see cref="PackageMergePair.FillsOnly"/>), or settle a conflict of an earlier one.
    /// </summary>
    /// <param name="pairs">The pairs, in the order to merge.</param>
    /// <param name="size">How many pairs fill a part. A part is larger when what belongs together is.</param>
    /// <returns>The parts, in the order to merge.</returns>
    public static IEnumerable<IReadOnlyList<PackageMergePair>> Split(IReadOnlyList<PackageMergePair> pairs, int size)
    {
        var parents = new Dictionary<Guid, Guid>();
        foreach (var together in pairs.GroupBy(pair => pair.TargetItemId, pair => pair.PackageItemId))
        {
            var first = Root(together.First());
            foreach (var other in together.Select(Root).Where(root => root != first).ToList())
            {
                parents[other] = first;
            }
        }

        var part = new List<PackageMergePair>();
        foreach (var group in pairs.GroupBy(pair => Root(pair.PackageItemId)))
        {
            var members = group.ToList();
            if (part.Count > 0 && part.Count + members.Count > size)
            {
                yield return part;
                part = [];
            }

            part.AddRange(members);
        }

        if (part.Count > 0)
        {
            yield return part;
        }

        Guid Root(Guid id)
        {
            while (parents.TryGetValue(id, out var parent))
            {
                id = parent;
            }

            return id;
        }
    }
}
