using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Domain.Tests.Collections;

/// <summary>
/// Where moved items take their place in a collection's manual order (E11-S03-T02, D702).
/// </summary>
public sealed class ManualOrderTests
{
    private readonly Id<MediaItem>[] items = [.. Enumerable.Range(0, 6).Select(_ => Id<MediaItem>.New())];

    [Fact]
    public void Move_BetweenRoomyNeighbours_WritesOnlyTheMovedItems_InTheGap()
    {
        var ordered = Ordered(0, 1024, 2048, 3072, 4096, 5120);

        // Items 1 and 2 go in front of item 5: between item 4 (4096) and item 5 (5120).
        var writes = ManualOrder.Move(ordered, [items[1], items[2]], items[5])!;

        Assert.Equal([items[1], items[2]], writes.Select(write => write.Key));
        Assert.All(writes, write => Assert.InRange(write.Value, 4097, 5119));
        Assert.True(writes[0].Value < writes[1].Value);
        Assert.Equal([items[0], items[3], items[4], items[1], items[2], items[5]], FinalOrder(ordered, writes));
    }

    [Fact]
    public void Move_ToTheStart_PutsTheBlockBelowTheFirstItem()
    {
        var ordered = Ordered(0, 1024, 2048);

        var writes = ManualOrder.Move(ordered, [items[2], items[1]], items[0])!;

        Assert.Equal([items[1], items[2]], writes.Select(write => write.Key));
        Assert.Equal([items[1], items[2], items[0]], FinalOrder(ordered, writes));
        Assert.All(writes, write => Assert.True(write.Value < 0));
    }

    [Fact]
    public void Move_ToTheEnd_AppendsAfterTheLastItem_KeepingTheBlocksOrder()
    {
        var ordered = Ordered(0, 1024, 2048, 3072);

        var writes = ManualOrder.Move(ordered, [items[2], items[0]], before: null)!;

        Assert.Equal([items[0], items[2]], writes.Select(write => write.Key));
        Assert.Equal([items[1], items[3], items[0], items[2]], FinalOrder(ordered, writes));
    }

    [Fact]
    public void Move_WithoutRoomBetweenNeighbours_NumbersTheWholeCollectionAfresh()
    {
        // Items 0 and 1 are a position apart and three items go between them.
        var ordered = Ordered(0, 1, 2, 3, 4, 5);

        var writes = ManualOrder.Move(ordered, [items[3], items[4], items[5]], items[1])!;

        Assert.Equal([items[0], items[3], items[4], items[5], items[1], items[2]], FinalOrder(ordered, writes));
        Assert.Equal(ManualOrder.Step, writes.Single(write => write.Key == items[3]).Value);
    }

    [Fact]
    public void Move_ToWhereTheyAre_ChangesNothing()
    {
        var ordered = Ordered(0, 1024, 2048, 3072);

        Assert.Null(ManualOrder.Move(ordered, [items[1], items[2]], items[3]));
        Assert.Null(ManualOrder.Move(ordered, [items[3]], before: null));
        Assert.Null(ManualOrder.Move(ordered, [items[0]], items[1]));
    }

    [Fact]
    public void Move_IgnoresUnknownItems_AndAnUnknownOrMovedTarget()
    {
        var ordered = Ordered(0, 1024, 2048);

        Assert.Null(ManualOrder.Move(ordered, [Id<MediaItem>.New()], items[0]));
        Assert.Null(ManualOrder.Move(ordered, [items[0]], Id<MediaItem>.New()));
        Assert.Null(ManualOrder.Move(ordered, [items[0], items[1]], items[1]));
    }

    [Fact]
    public void Move_ToTheStartWithTheFirstItemSelected_GathersTheBlockBeforeTheNextItemThatStays()
    {
        var ordered = Ordered(0, 1024, 2048, 3072);

        // Items 0 and 3 go "to the start": the target is item 0 itself, so they land before item 1.
        var writes = ManualOrder.Move(ordered, [items[0], items[3]], items[0])!;

        Assert.Equal([items[0], items[3], items[1], items[2]], FinalOrder(ordered, writes));

        // Dropping next to a moved last item means the end.
        var atEnd = ManualOrder.Move(ordered, [items[1], items[3]], items[3])!;
        Assert.Equal([items[0], items[2], items[1], items[3]], FinalOrder(ordered, atEnd));
    }

    [Fact]
    public void Renumber_WritesOnlyTheItemsWhosePositionChanges()
    {
        var ordered = Ordered(0, 1024, 5000);

        var writes = ManualOrder.Renumber([items[0], items[1], items[2]], ordered);

        Assert.Equal([(items[2], 2048L)], writes.Select(write => (write.Key, write.Value)));
    }

    private static List<Id<MediaItem>> FinalOrder(
        IReadOnlyList<KeyValuePair<Id<MediaItem>, long>> ordered,
        IReadOnlyList<KeyValuePair<Id<MediaItem>, long>> writes)
    {
        var positions = ordered.ToDictionary(entry => entry.Key, entry => entry.Value);
        foreach (var (item, position) in writes)
        {
            positions[item] = position;
        }

        return [.. positions.OrderBy(entry => entry.Value).Select(entry => entry.Key)];
    }

    private List<KeyValuePair<Id<MediaItem>, long>> Ordered(params long[] positions) =>
        [.. positions.Select((position, index) => new KeyValuePair<Id<MediaItem>, long>(items[index], position))];
}
