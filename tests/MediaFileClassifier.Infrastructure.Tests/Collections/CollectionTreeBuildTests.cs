using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.Collections.GetCollectionTree;

namespace MediaFileClassifier.Infrastructure.Tests.Collections;

/// <summary>
/// Tests for building the collection tree from the flat list, without a database.
/// </summary>
public sealed class CollectionTreeBuildTests
{
    [Fact]
    public void Build_AVeryDeepChain_BuildsEveryLevelWithoutOverflowingTheStack()
    {
        const int Depth = 50_000;
        var now = DateTimeOffset.UnixEpoch;
        List<CollectionSummary> collections = [];
        Id<Collection>? parent = null;
        for (var level = 0; level < Depth; level++)
        {
            var id = Id<Collection>.New();
            collections.Add(new CollectionSummary(id, $"Level {level}", parent, now, null, 0, now));
            parent = id;
        }

        var roots = CollectionTree.Build(collections, new Dictionary<Id<Collection>, int>());

        var root = Assert.Single(roots);
        Assert.Equal(Depth - 1, root.DescendantCount);
        Assert.Equal(Depth, CollectionTree.Flatten(root).Count());
        Assert.Equal(Depth - 1, CollectionTree.Flatten(root).Last().Depth);
    }

    [Fact]
    public void Build_SiblingsAndLoops_KeepsNameOrderAndShowsEveryCollectionOnce()
    {
        var now = DateTimeOffset.UnixEpoch;
        var (a, b, c, loop1, loop2) = (Id<Collection>.New(), Id<Collection>.New(), Id<Collection>.New(), Id<Collection>.New(), Id<Collection>.New());
        CollectionSummary[] collections =
        [
            new(a, "A", null, now, null, 0, now),
            new(c, "C", a, now, null, 0, now),
            new(b, "B", a, now, null, 0, now),
            new(loop1, "Loop 1", loop2, now, null, 0, now),
            new(loop2, "Loop 2", loop1, now, null, 0, now),
        ];

        var roots = CollectionTree.Build(collections, new Dictionary<Id<Collection>, int> { [a] = 5 });

        Assert.Equal([a, loop1], roots.Select(node => node.Collection.Id));
        Assert.Equal([b, c], roots[0].Children.Select(node => node.Collection.Id));
        Assert.Equal(5, roots[0].TotalItemCount);
        Assert.Equal(2, roots[0].DescendantCount);
        Assert.Equal([loop2], roots[1].Children.Select(node => node.Collection.Id));
        Assert.Equal(5, roots.SelectMany(CollectionTree.Flatten).Count());
    }
}
