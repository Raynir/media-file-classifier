namespace MediaFileClassifier.Ui.Search.Popup;

/// <summary>
/// What a section sees of the search box when it is asked for rows or told a row was chosen.
/// </summary>
/// <param name="Text">The box text; empty in <see cref="SearchPopupMode.Empty"/>.</param>
/// <param name="Caret">The caret's index in <paramref name="Text"/>, between 0 and its length.</param>
public sealed record SearchPopupContext(string Text, int Caret)
{
    /// <summary>
    /// Gets the mode the popup is in for this text.
    /// </summary>
    public SearchPopupMode Mode => Text.Length == 0 ? SearchPopupMode.Empty : SearchPopupMode.Typing;
}
