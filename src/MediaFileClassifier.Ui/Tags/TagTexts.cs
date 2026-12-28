using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Tags;

/// <summary>
/// The phrases that the Tags page, its dialogs and its notifications share.
/// </summary>
internal static class TagTexts
{
    private const int NamedSearches = 3;

    /// <summary>Gets "1 item" or "418 items".</summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="count">The number of items.</param>
    /// <returns>The phrase.</returns>
    public static string Items(Localizer localizer, int count) =>
        count == 1 ? localizer.Get("Tags_Items_One") : localizer.Format("Tags_Items", Format.Number(count));

    /// <summary>Gets "puppy", "puppy and doggy" or "a, b and c".</summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="tags">The tags.</param>
    /// <returns>The phrase.</returns>
    public static string Join(Localizer localizer, IReadOnlyList<TagName> tags)
    {
        if (tags.Count < 2)
        {
            return tags.Count == 0 ? string.Empty : tags[0].Value;
        }

        var first = string.Join(", ", tags.Take(tags.Count - 1).Select(tag => tag.Value));
        return localizer.Format("Tags_List_And", first, tags[^1].Value);
    }

    /// <summary>Gets the warning about saved searches, naming up to three of them, or nothing without one.</summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="names">The names of the saved searches.</param>
    /// <returns>The warning, or <see langword="null"/>.</returns>
    public static string? SavedSearches(Localizer localizer, IReadOnlyList<string> names)
    {
        if (names.Count == 0)
        {
            return null;
        }

        var listed = string.Join(", ", names.Take(NamedSearches));
        if (names.Count > NamedSearches)
        {
            listed = localizer.Format("Tags_SavedSearches_More", listed, Format.Number(names.Count - NamedSearches));
        }

        return names.Count == 1
            ? localizer.Format("Tags_SavedSearches_One", listed)
            : localizer.Format("Tags_SavedSearches", Format.Number(names.Count), listed);
    }
}
