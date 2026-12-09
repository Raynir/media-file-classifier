using Avalonia.Media;

namespace MediaFileClassifier.Ui.Search.Popup;

/// <summary>
/// One row of a section, in the shared row anatomy: an icon, the primary text, a caption and a trailing text
/// (a count, a time). All text is already localized by the section.
/// </summary>
public sealed record SearchPopupRow
{
    /// <summary>
    /// Gets the primary text.
    /// </summary>
    public required string Text { get; init; }

    /// <summary>
    /// Gets the secondary text after it (such as the kind of a suggestion), or <see langword="null"/>.
    /// </summary>
    public string? Caption { get; init; }

    /// <summary>
    /// Gets the text at the row's end (a count, a time), or <see langword="null"/>.
    /// </summary>
    public string? Trailing { get; init; }

    /// <summary>
    /// Gets the icon (a geometry from <c>Icons.axaml</c>), or <see langword="null"/> for none.
    /// </summary>
    public Geometry? Icon { get; init; }

    /// <summary>
    /// Gets what a screen reader says for the row, or <see langword="null"/> to use <see cref="Text"/>.
    /// </summary>
    public string? AutomationName { get; init; }

    /// <summary>
    /// Gets a value indicating whether Delete removes the row (the section's <c>Remove</c> is then called).
    /// </summary>
    public bool CanRemove { get; init; }

    /// <summary>
    /// Gets the section's own data for the row (an id, a model), handed back in <c>Activate</c> and <c>Remove</c>.
    /// </summary>
    public object? Payload { get; init; }
}
