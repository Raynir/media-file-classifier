using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.DataAccess.Database;

namespace MediaFileClassifier.Infrastructure.DataAccess.Repositories;

/// <summary>
/// Leaves out the items hidden behind the main item of their pair (E03-S08-T06), so a pair is shown and counted once.
/// </summary>
internal static class HiddenItems
{
    /// <summary>
    /// The items that aren't hidden.
    /// </summary>
    /// <param name="items">The items.</param>
    /// <param name="db">The library.</param>
    /// <returns>The items shown on their own.</returns>
    public static IQueryable<MediaItem> WithoutHidden(this IQueryable<MediaItem> items, LibraryDbContext db) =>
        items.Where(item => !db.ItemPairs.Any(pair => pair.ItemId == item.Id));

    /// <summary>
    /// The same condition in SQL.
    /// </summary>
    /// <param name="alias">The alias of <c>media_item</c> in the statement.</param>
    /// <returns>The condition.</returns>
    public static string IsShown(string alias) => $"""NOT EXISTS (SELECT 1 FROM "item_pair" hp WHERE hp."item_id" = {alias}."id")""";
}
