using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Text;

namespace MediaFileClassifier.Ui.ViewModels.Review;

/// <summary>
/// One entry of a list or tag cell of the re-analysis comparison (E08-S06-T01): an object, a scene or a tag, marked
/// "+entry" (underlined) when the new run added it and "−entry" (struck through) when it dropped it, so colour is never
/// the only cue. A decidable tag chip takes ✓ or ✕ (E08-S06-T02, D362, D413).
/// </summary>
public sealed partial class ComparisonChip : ObservableObject
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ComparisonChip"/> class.
    /// </summary>
    /// <param name="text">What the chip shows, with its + or − sign.</param>
    /// <param name="kind">Same, Inserted (added by the new run) or Removed (dropped by it).</param>
    public ComparisonChip(string text, DiffKind kind)
    {
        Text = text;
        Kind = kind;
    }

    /// <summary>
    /// Gets what the chip shows, with its + or − sign.
    /// </summary>
    public string Text { get; }

    /// <summary>
    /// Gets whether the new run added or dropped the entry.
    /// </summary>
    public DiffKind Kind { get; }

    /// <summary>
    /// Gets a value indicating whether the new run added the entry.
    /// </summary>
    public bool IsInserted => Kind == DiffKind.Inserted;

    /// <summary>
    /// Gets a value indicating whether the new run dropped the entry.
    /// </summary>
    public bool IsRemoved => Kind == DiffKind.Removed;

    /// <summary>
    /// Gets a value indicating whether the chip is shown for information only: the user owns the tag and there is
    /// nothing to decide about it.
    /// </summary>
    public bool IsNeutral { get; init; }

    /// <summary>
    /// Gets the chip's tooltip, or <see langword="null"/>.
    /// </summary>
    public string? Tip { get; init; }

    /// <summary>
    /// Gets the tag change the chip shows, or <see langword="null"/> for a list entry or an unchanged tag.
    /// </summary>
    public TagComparison? Tag { get; init; }

    /// <summary>
    /// Gets a value indicating whether the chip offers ✓ and ✕.
    /// </summary>
    public bool IsDecidable => Tag is not null && !IsNeutral;

    /// <summary>
    /// Gets the ✓ button's text, e.g. "✓ add" or "✓ remove".
    /// </summary>
    public string AcceptLabel { get; init; } = string.Empty;

    /// <summary>
    /// Gets the ✕ button's text, e.g. "✕ dismiss" or "✕ keep".
    /// </summary>
    public string DismissLabel { get; init; } = string.Empty;

    /// <summary>
    /// Gets the ✓ button's accessible name, e.g. "Add dog".
    /// </summary>
    public string AcceptName { get; init; } = string.Empty;

    /// <summary>
    /// Gets the ✕ button's accessible name, e.g. "Dismiss dog".
    /// </summary>
    public string DismissName { get; init; } = string.Empty;

    /// <summary>
    /// Gets or sets the choice: <see langword="true"/> for ✓ (follow the new run), <see langword="false"/> for ✕, or
    /// <see langword="null"/> while undecided.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAccepted), nameof(IsDismissed))]
    public partial bool? Decision { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether ✓ is chosen; unchecking it leaves the chip undecided.
    /// </summary>
    public bool IsAccepted
    {
        get => Decision == true;
        set => Decision = value ? true : Decision == true ? null : Decision;
    }

    /// <summary>
    /// Gets or sets a value indicating whether ✕ is chosen; unchecking it leaves the chip undecided.
    /// </summary>
    public bool IsDismissed
    {
        get => Decision == false;
        set => Decision = value ? false : Decision == false ? null : Decision;
    }
}

/// <summary>
/// One cell of the re-analysis comparison (E08-S06-T01): a text with its word differences, a list of chips, or a
/// placeholder ("—" for no value, "Not kept" for a previous run that wasn't retained).
/// </summary>
public sealed class ComparisonCell
{
    private ComparisonCell(string? placeholder, IReadOnlyList<DiffSegment> segments, IReadOnlyList<ComparisonChip> chips, string text)
    {
        Placeholder = placeholder;
        Segments = segments;
        Chips = chips;
        Text = text;
    }

    /// <summary>
    /// Gets the placeholder the cell shows instead of a value, or <see langword="null"/>.
    /// </summary>
    public string? Placeholder { get; }

    /// <summary>
    /// Gets a text value's segments: Same, and Removed (in the previous column) or Inserted (in the new column).
    /// </summary>
    public IReadOnlyList<DiffSegment> Segments { get; }

    /// <summary>
    /// Gets a list value's entries.
    /// </summary>
    public IReadOnlyList<ComparisonChip> Chips { get; }

    /// <summary>
    /// Gets the cell as plain text, for its accessible name.
    /// </summary>
    public string Text { get; }

    /// <summary>
    /// Gets a value indicating whether the cell shows a placeholder.
    /// </summary>
    public bool IsPlaceholder => Placeholder is not null;

    /// <summary>
    /// Gets a value indicating whether the cell shows a text.
    /// </summary>
    public bool IsText => Placeholder is null && Segments.Count > 0;

    /// <summary>
    /// Gets a value indicating whether the cell shows chips.
    /// </summary>
    public bool IsChips => Placeholder is null && Chips.Count > 0;

    /// <summary>
    /// Creates a placeholder cell.
    /// </summary>
    /// <param name="text">The placeholder.</param>
    /// <returns>The cell.</returns>
    public static ComparisonCell ForPlaceholder(string text) => new(text, [], [], text);

    /// <summary>
    /// Creates a text cell.
    /// </summary>
    /// <param name="segments">The text's segments.</param>
    /// <returns>The cell.</returns>
    public static ComparisonCell ForText(IReadOnlyList<DiffSegment> segments) =>
        new(null, segments, [], string.Join(' ', segments.Select(segment => segment.Text)));

    /// <summary>
    /// Creates a chip cell.
    /// </summary>
    /// <param name="chips">The entries.</param>
    /// <returns>The cell.</returns>
    public static ComparisonCell ForChips(IReadOnlyList<ComparisonChip> chips) =>
        new(null, [], chips, string.Join(", ", chips.Select(chip => chip.Text)));
}
