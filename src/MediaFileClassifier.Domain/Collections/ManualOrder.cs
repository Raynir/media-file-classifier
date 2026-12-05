using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;

namespace MediaFileClassifier.Domain.Collections;

/// <summary>
/// Works out where the items of a collection go when some of them are moved in its manual order (E11-S03-T02, D702).
/// Positions are sparse numbers, so a drop writes only the moved items: they take evenly spaced positions in the gap
/// between their new neighbours. Only when the gap is too small are all positions rewritten, <see cref="Step"/> apart.
/// </summary>
public static class ManualOrder
{
    /// <summary>
    /// The distance between the positions of neighbours that were numbered afresh, and between appended items.
    /// </summary>
    public const long Step = 1024;

    /// <summary>
    /// Moves items to just before another one, or to the end.
    /// </summary>
    /// <param name="ordered">The collection's items with their positions, in manual order.</param>
    /// <param name="moved">The items to move. Those not in the collection are ignored; the others keep the order they
    /// have in the collection, whatever order they are listed in.</param>
    /// <param name="before">The item the moved ones go in front of, or <see langword="null"/> for the end. It must be
    /// in the collection. When it is one of the moved items, they go in front of the next item that stays.</param>
    /// <returns>The positions to write, or <see langword="null"/> when nothing moves.</returns>
    public static IReadOnlyList<KeyValuePair<Id<MediaItem>, long>>? Move(
        IReadOnlyList<KeyValuePair<Id<MediaItem>, long>> ordered,
        IReadOnlyCollection<Id<MediaItem>> moved,
        Id<MediaItem>? before)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        ArgumentNullException.ThrowIfNull(moved);

        var movedSet = moved.ToHashSet();
        var block = ordered.Where(entry => movedSet.Contains(entry.Key)).ToList();
        var rest = ordered.Where(entry => !movedSet.Contains(entry.Key)).ToList();
        if (block.Count == 0)
        {
            return null;
        }

        var index = rest.Count;
        if (before is { } target)
        {
            if (movedSet.Contains(target))
            {
                // A drop next to a moved item lands before the next item that stays.
                var next = ordered.SkipWhile(entry => entry.Key != target).Skip(1).FirstOrDefault(entry => !movedSet.Contains(entry.Key));
                index = next.Key == default ? rest.Count : rest.FindIndex(entry => entry.Key == next.Key);
            }
            else
            {
                index = rest.FindIndex(entry => entry.Key == target);
            }

            if (index < 0)
            {
                return null;
            }
        }

        var final = rest.Take(index).Concat(block).Concat(rest.Skip(index)).ToList();
        if (final.Select(entry => entry.Key).SequenceEqual(ordered.Select(entry => entry.Key)))
        {
            return null;
        }

        var count = block.Count;
        long[]? positions = null;
        if (index > 0 && index < rest.Count)
        {
            var (lower, upper) = (rest[index - 1].Value, rest[index].Value);
            if (upper - lower > count)
            {
                var step = (upper - lower) / (count + 1);
                positions = [.. Enumerable.Range(1, count).Select(k => lower + (step * k))];
            }
        }
        else if (index == 0 && rest.Count > 0)
        {
            var upper = rest[0].Value;
            positions = [.. Enumerable.Range(0, count).Select(k => upper - (Step * (count - k)))];
        }
        else if (index > 0)
        {
            var lower = rest[index - 1].Value;
            positions = [.. Enumerable.Range(1, count).Select(k => lower + (Step * k))];
        }

        if (positions is not null)
        {
            return [.. block.Select((entry, k) => new KeyValuePair<Id<MediaItem>, long>(entry.Key, positions[k]))];
        }

        return Renumber([.. final.Select(entry => entry.Key)], ordered);
    }

    /// <summary>
    /// Numbers items afresh, <see cref="Step"/> apart, in the order given.
    /// </summary>
    /// <param name="order">The items in their new order.</param>
    /// <param name="current">Their positions now, so that items whose position stays aren't written, or
    /// <see langword="null"/> to write them all.</param>
    /// <returns>The positions to write.</returns>
    public static IReadOnlyList<KeyValuePair<Id<MediaItem>, long>> Renumber(
        IReadOnlyList<Id<MediaItem>> order,
        IReadOnlyList<KeyValuePair<Id<MediaItem>, long>>? current = null)
    {
        ArgumentNullException.ThrowIfNull(order);

        var now = current?.ToDictionary(entry => entry.Key, entry => entry.Value);
        List<KeyValuePair<Id<MediaItem>, long>> writes = [];
        for (var i = 0; i < order.Count; i++)
        {
            var position = Step * i;
            if (now is null || !now.TryGetValue(order[i], out var existing) || existing != position)
            {
                writes.Add(new(order[i], position));
            }
        }

        return writes;
    }
}
