using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.Collections.GetCollectionTree;

/// <summary>
/// Gets the collections as a tree (E11-S04-T01) for the navigation panel, the "Move to…" picker and the Collection
/// filter: top-level collections first, each with its sub-collections, siblings in name order. The counts leave out
/// Excluded items and include missing ones.
/// </summary>
/// <returns>The top-level collections; empty when no library is open.</returns>
public sealed record GetCollectionTreeQuery : IRequest<IReadOnlyList<CollectionTreeNode>>;

/// <summary>
/// A collection in the tree.
/// </summary>
/// <param name="Collection">The collection; its <see cref="CollectionSummary.ItemCount"/> counts its own items only.</param>
/// <param name="Depth">0 for a top-level collection, 1 for its children, and so on.</param>
/// <param name="TotalItemCount">Its items and its descendants' items, each item once.</param>
/// <param name="DescendantCount">Its sub-collections at every depth.</param>
/// <param name="Children">Its direct sub-collections, in name order.</param>
public sealed record CollectionTreeNode(
    CollectionSummary Collection,
    int Depth,
    int TotalItemCount,
    int DescendantCount,
    IReadOnlyList<CollectionTreeNode> Children)
{
    /// <summary>
    /// Gets the items that show only through its sub-collections: the "12" in "132 items (120 + 12 in sub-collections)".
    /// </summary>
    public int SubCollectionItemCount => Math.Max(0, TotalItemCount - Collection.ItemCount);
}

/// <summary>
/// Handles <see cref="GetCollectionTreeQuery"/> for the open library.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class GetCollectionTreeQueryHandler(ILibrarySession session) : IRequestHandler<GetCollectionTreeQuery, IReadOnlyList<CollectionTreeNode>>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CollectionTreeNode>> Handle(GetCollectionTreeQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (session.Current is not { } library)
        {
            return [];
        }

        var collections = await library.Collections.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var totals = await library.Collections.GetTotalItemCountsAsync(cancellationToken).ConfigureAwait(false);
        return CollectionTree.Build(collections, totals);
    }
}

/// <summary>
/// Builds the collection tree from the flat list. A collection whose parent is gone shows at the top level, and so does
/// one in a loop, which only a damaged database could hold, so every collection shows exactly once.
/// </summary>
internal static class CollectionTree
{
    /// <summary>
    /// Builds the tree.
    /// </summary>
    /// <param name="collections">Every collection.</param>
    /// <param name="totals">The total item counts by collection; a missing one counts as 0.</param>
    /// <returns>The top-level nodes, in name order.</returns>
    public static IReadOnlyList<CollectionTreeNode> Build(IReadOnlyList<CollectionSummary> collections, IReadOnlyDictionary<Id<Collection>, int> totals)
    {
        var known = collections.Select(collection => collection.Id).ToHashSet();
        var children = collections
            .Where(collection => collection.ParentId is { } parentId && known.Contains(parentId))
            .ToLookup(collection => collection.ParentId!.Value);
        HashSet<Id<Collection>> placed = [];

        // Iterative, so a very deep chain can't overflow the stack. Visits in depth-first order, checking "placed" when a
        // collection is reached, then builds the nodes from the last visited back, so children exist before their parent.
        CollectionTreeNode Node(CollectionSummary root, int rootDepth)
        {
            List<(CollectionSummary Collection, int Depth)> visited = [];
            List<int> parents = [];
            Stack<(CollectionSummary Collection, int Depth, int Parent)> pending = new([(root, rootDepth, -1)]);
            while (pending.TryPop(out var current))
            {
                if (current.Parent >= 0 && !placed.Add(current.Collection.Id))
                {
                    continue;
                }

                var index = visited.Count;
                visited.Add((current.Collection, current.Depth));
                parents.Add(current.Parent);
                foreach (var child in CollectionNames.Sort(children[current.Collection.Id]).Reverse())
                {
                    pending.Push((child, current.Depth + 1, index));
                }
            }

            var childNodes = new List<CollectionTreeNode>?[visited.Count];
            CollectionTreeNode? built = null;
            for (var index = visited.Count - 1; index >= 0; index--)
            {
                var nodes = childNodes[index] ?? [];
                nodes.Reverse();
                built = new CollectionTreeNode(
                    visited[index].Collection,
                    visited[index].Depth,
                    totals.GetValueOrDefault(visited[index].Collection.Id),
                    nodes.Sum(node => node.DescendantCount + 1),
                    nodes);
                if (parents[index] >= 0)
                {
                    (childNodes[parents[index]] ??= []).Add(built);
                }
            }

            return built!;
        }

        List<CollectionTreeNode> roots = [];
        foreach (var collection in CollectionNames.Sort(collections.Where(collection => collection.ParentId is not { } parentId || !known.Contains(parentId))))
        {
            placed.Add(collection.Id);
            roots.Add(Node(collection, 0));
        }

        // Collections in a loop aren't reached from the top level; each loop shows from its first collection by name.
        foreach (var collection in CollectionNames.Sort(collections))
        {
            if (placed.Add(collection.Id))
            {
                roots.Add(Node(collection, 0));
            }
        }

        return roots;
    }

    /// <summary>
    /// Lists a collection and its descendants depth-first, each parent before its children and siblings in name order:
    /// the order of their items when a parent shows its sub-collections.
    /// </summary>
    /// <param name="node">The collection.</param>
    /// <returns>The collections.</returns>
    public static IEnumerable<CollectionTreeNode> Flatten(CollectionTreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        Stack<CollectionTreeNode> pending = new([node]);
        while (pending.TryPop(out var current))
        {
            yield return current;
            for (var index = current.Children.Count - 1; index >= 0; index--)
            {
                pending.Push(current.Children[index]);
            }
        }
    }

    /// <summary>
    /// Finds a collection in the tree.
    /// </summary>
    /// <param name="roots">The top-level nodes.</param>
    /// <param name="id">The collection.</param>
    /// <returns>Its node, or <see langword="null"/>.</returns>
    public static CollectionTreeNode? Find(IEnumerable<CollectionTreeNode> roots, Id<Collection> id) =>
        roots.SelectMany(Flatten).FirstOrDefault(node => node.Collection.Id == id);
}
