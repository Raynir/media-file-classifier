using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.Ui.ViewModels.Review;

/// <summary>
/// A row of the re-analysis comparison (E08-S06-T01): a field, or the tags, with the previous run's value, the new
/// run's value and the user value.
/// </summary>
public sealed partial class ComparisonRowViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ComparisonRowViewModel"/> class.
    /// </summary>
    /// <param name="label">The field's name.</param>
    /// <param name="isChanged">Whether the row needs a decision.</param>
    /// <param name="previous">The previous run's cell.</param>
    /// <param name="next">The new run's cell.</param>
    /// <param name="user">The user value's cell.</param>
    public ComparisonRowViewModel(string label, bool isChanged, ComparisonCell previous, ComparisonCell next, ComparisonCell user)
    {
        Label = label;
        IsChanged = isChanged;
        Previous = previous;
        New = next;
        User = user;
    }

    /// <summary>
    /// Gets the field's name.
    /// </summary>
    public string Label { get; }

    /// <summary>
    /// Gets a value indicating whether the row needs a decision: it is tinted and listed, not collapsed.
    /// </summary>
    public bool IsChanged { get; }

    /// <summary>
    /// Gets the previous run's value.
    /// </summary>
    public ComparisonCell Previous { get; }

    /// <summary>
    /// Gets the new run's value.
    /// </summary>
    public ComparisonCell New { get; }

    /// <summary>
    /// Gets the user value, or a placeholder.
    /// </summary>
    public ComparisonCell User { get; }

    /// <summary>
    /// Gets the field the row compares, or <see langword="null"/> for the tags row.
    /// </summary>
    public FieldComparison? Field { get; init; }

    /// <summary>
    /// Gets the tag changes of the tags row; empty on a field row.
    /// </summary>
    public IReadOnlyList<TagComparison> TagChanges { get; init; } = [];

    /// <summary>
    /// Gets a value indicating whether the user value is the user's own edit.
    /// </summary>
    public bool IsEdited { get; init; }

    /// <summary>
    /// Gets a value indicating whether the user value is an AI value the user accepted.
    /// </summary>
    public bool IsAccepted { get; init; }

    /// <summary>
    /// Gets a value indicating whether the comparison shows the Your value column: some compared field has a user value.
    /// </summary>
    public bool ShowsUserColumn { get; init; }

    /// <summary>
    /// Gets the tooltip naming the runs of the row's analyzer when they aren't the ones in the header, or
    /// <see langword="null"/>.
    /// </summary>
    public string? RunsTip { get; init; }

    /// <summary>
    /// Gets the row's accessible name, e.g. "Title, changed. Previous: Beach. New: Beach day. Your value: Sunny day, edited".
    /// </summary>
    public string AccessibleName { get; init; } = string.Empty;
}
