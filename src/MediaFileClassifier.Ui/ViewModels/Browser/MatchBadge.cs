using Avalonia;
using Avalonia.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Browsing;

namespace MediaFileClassifier.Ui.ViewModels.Browser;

/// <summary>
/// One icon badge of a result tile that says where the search matched (E09-S06-T01, D884). Badges are decorative: the
/// tile's accessible name already lists the reasons.
/// </summary>
/// <param name="Icon">The icon, or <see langword="null"/> for the "+N" chip.</param>
/// <param name="Text">The chip's text for "+N", or <see langword="null"/> for an icon badge.</param>
/// <param name="ToolTip">What the badge stands for.</param>
public sealed record MatchBadge(Geometry? Icon, string? Text, string ToolTip)
{
    /// <summary>
    /// The most badges a tile draws before the rest collapse into "+N".
    /// </summary>
    public const int MaxOnTile = 3;

    /// <summary>
    /// The most badges at the smallest tile size.
    /// </summary>
    public const int MaxOnSmallTile = 2;

    /// <summary>
    /// The most badges in a list row, which is wider.
    /// </summary>
    public const int MaxInRow = 4;

    private static readonly Dictionary<string, Geometry?> Icons = [];

    // Moment carriers (Visual, Transcript) first because they can jump; "Other" has no badge (it's in the tooltip only).
    private static readonly (SearchFields Field, string Icon, string Name)[] Fields =
    [
        (SearchFields.Transcript, "Icon.Speech", "Search_Field_Transcript"),
        (SearchFields.Title, "Icon.Title", "Search_Field_Title"),
        (SearchFields.Tags, "Icon.Tag", "Search_Field_Tags"),
        (SearchFields.Description, "Icon.Description", "Search_Field_Description"),
        (SearchFields.OcrText, "Icon.TextScan", "Search_Field_OcrText"),
        (SearchFields.FileName, "Icon.File", "Search_Field_FileName"),
    ];

    /// <summary>
    /// Gets the badges of a result, in priority order, at most <paramref name="max"/> icons, then the rest as one "+N" chip.
    /// </summary>
    /// <param name="match">Why the item matched, or <see langword="null"/> while browsing.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="max">The most badges before "+N" (<see cref="MaxOnTile"/> or <see cref="MaxOnSmallTile"/>).</param>
    /// <returns>The badges; empty while browsing, for the source of find-similar, and for a less-relevant-only match.</returns>
    public static IReadOnlyList<MatchBadge> For(ResultMatch? match, Localizer localizer, int max = MaxOnTile)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        if (match is null or { IsSource: true })
        {
            return [];
        }

        var all = new List<(string Icon, string Name)>(Fields.Length + 1);
        if (match.IsSemantic)
        {
            all.Add(("Icon.Visual", localizer.Get("Search_VisualMatch")));
        }

        foreach (var (field, icon, name) in Fields)
        {
            if (match.Fields.HasFlag(field))
            {
                all.Add((icon, localizer.Get(name)));
            }
        }

        // Visual and Transcript lead; Fields lists Transcript first, so only the eye needs to precede it.
        if (all.Count == 0)
        {
            return [];
        }

        var shown = Math.Min(all.Count, max);
        var badges = new List<MatchBadge>(shown + 1);
        for (var i = 0; i < shown; i++)
        {
            badges.Add(new MatchBadge(IconFor(all[i].Icon)!, null, all[i].Name));
        }

        if (shown < all.Count)
        {
            var hidden = all.Skip(shown).Select(entry => entry.Name).ToList();
            badges.Add(new MatchBadge(null, localizer.Format("Match_Badge_More", hidden.Count), localizer.Format("Match_Badge_MoreTip", string.Join(", ", hidden))));
        }

        return badges;
    }

    internal static Geometry? IconFor(string key)
    {
        if (!Icons.TryGetValue(key, out var icon) || icon is null)
        {
            icon = Application.Current?.TryGetResource(key, null, out var resource) == true && resource is Geometry geometry ? geometry : null;
            if (icon is not null)
            {
                Icons[key] = icon;
            }
        }

        return icon;
    }
}
