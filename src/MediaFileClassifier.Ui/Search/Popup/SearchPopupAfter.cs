namespace MediaFileClassifier.Ui.Search.Popup;

/// <summary>
/// What the popup does once a row was activated.
/// </summary>
public enum SearchPopupAfter
{
    /// <summary>
    /// Closes the popup (the usual case, D771).
    /// </summary>
    Close,

    /// <summary>
    /// Asks every section for rows again, for the box's current text, and closes only if none has any (a chosen
    /// suggestion that leaves more to suggest).
    /// </summary>
    Refresh,

    /// <summary>
    /// Shows the section's <see cref="ISearchPopupSection.Panel"/> in the popup in place of the list.
    /// </summary>
    ShowPanel,
}
