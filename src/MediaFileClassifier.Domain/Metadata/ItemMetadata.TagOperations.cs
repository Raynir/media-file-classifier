using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;

namespace MediaFileClassifier.Domain.Metadata;

/// <summary>
/// Library-wide tag operations on one item (E07-S05-T02). They rewrite the stored assignments of every layer and run,
/// also of previous and staged runs: a previous run with the old name would make the next analysis look like a new
/// suggestion (D397).
/// </summary>
public sealed partial class ItemMetadata
{
    /// <summary>
    /// Gives tags another name, for a rename or merge. Each assignment keeps its source (D1175), and a layer or run that
    /// would have the target twice keeps one. A tag the user rejected here stays as it is, rejection and all, so the item
    /// never gets a tag it didn't show. Where the target is rejected, the rejection stays and the merged tag doesn't show.
    /// </summary>
    /// <param name="sources">The names to replace. The target itself is among them only to change its spelling.</param>
    /// <param name="target">The new name.</param>
    /// <param name="otherForm">The target's written other-language form; without one it's derived from the dictionary.</param>
    /// <returns>Whether anything stored changed.</returns>
    public bool ReplaceTags(IReadOnlyCollection<TagName> sources, TagName target, string? otherForm)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(target);

        var from = sources.Where(source => !rejections.ContainsKey(source)).ToHashSet();
        var old = tags.Where(tag => from.Contains(tag.Tag) && tag.Tag.Value != target.Value).ToList();
        if (old.Count == 0)
        {
            return false;
        }

        // The runs that gave the target already: a source of theirs says nothing new about it.
        var knew = tags.Where(tag => tag.RunId is not null && tag.Tag == target && !from.Contains(tag.Tag)).Select(tag => tag.RunId!.Value).ToHashSet();
        tags.RemoveAll(old.Contains);
        foreach (var layer in old.GroupBy(tag => (tag.Source, tag.RunId)))
        {
            // The user layer isn't hidden by a rejection, so the merged tag would show against the user's word.
            if (tags.Any(tag => tag.Source == layer.Key.Source && tag.RunId == layer.Key.RunId && tag.Tag == target)
                || (layer.Key.Source == MetadataSource.User && rejections.ContainsKey(target)))
            {
                continue;
            }

            // The most certain one stands for the others; a tag the user typed counts more than one they accepted.
            var kept = layer.OrderByDescending(tag => tag.Origin == UserValueOrigin.Edited).ThenByDescending(tag => tag.Confidence ?? -1).First();
            tags.Add(kept.Renamed(target, otherForm));
        }

        MoveSuggestions(from, target, knew);
        return true;
    }

    /// <summary>
    /// Deletes tags from every layer and run (D1176). A rejection stays, since the user rejected the name on this item.
    /// </summary>
    /// <param name="names">The tags.</param>
    /// <returns>Whether anything stored changed.</returns>
    public bool DeleteTags(IReadOnlyCollection<TagName> names)
    {
        ArgumentNullException.ThrowIfNull(names);

        var removed = tags.RemoveAll(tag => names.Contains(tag.Tag));
        foreach (var name in names)
        {
            tagSuggestions.Remove(name);
        }

        return removed > 0;
    }

    // A suggestion moves along only while it still says something new about the target.
    private void MoveSuggestions(HashSet<TagName> from, TagName target, HashSet<Id<AnalysisRun>> knew)
    {
        var moved = tagSuggestions.Values.Where(suggestion => from.Contains(suggestion.Tag)).ToList();
        foreach (var suggestion in moved)
        {
            tagSuggestions.Remove(suggestion.Tag);
        }

        if (tagSuggestions.ContainsKey(target) || rejections.ContainsKey(target))
        {
            return;
        }

        foreach (var suggestion in moved)
        {
            var run = GetRun(suggestion.RunId);
            var given = tags.Any(tag => tag.RunId == run.Id && tag.Tag == target);
            var isNews = suggestion.Kind == TagSuggestionKind.Added
                ? given && !HasUserTag(target) && !knew.Contains(run.Id) && !GetPreviousRuns(run.Analyzer).Take(1).Any(previous => knew.Contains(previous.Id))
                : !given && tags.Any(tag => tag.Source == MetadataSource.User && tag.Tag == target && tag.AcceptedFrom?.Analyzer == run.Analyzer);
            if (isNews)
            {
                tagSuggestions[target] = new TagSuggestion(ItemId, target, suggestion.RunId, suggestion.Kind);
                return;
            }
        }
    }
}
