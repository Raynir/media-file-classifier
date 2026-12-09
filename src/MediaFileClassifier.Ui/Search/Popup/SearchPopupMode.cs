namespace MediaFileClassifier.Ui.Search.Popup;

/// <summary>
/// When the search popup is asked for rows: the box is empty (focused or holding only a chip) or has text.
/// </summary>
[Flags]
public enum SearchPopupMode
{
    /// <summary>
    /// No mode; a section that declares it never shows.
    /// </summary>
    None = 0,

    /// <summary>
    /// The box is empty: focused with no text, or holding only a reference-image or "Find similar" chip (D771).
    /// </summary>
    Empty = 1,

    /// <summary>
    /// The box has text.
    /// </summary>
    Typing = 2,

    /// <summary>
    /// Both modes.
    /// </summary>
    Any = Empty | Typing,
}
