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

    /// <summary>
    /// Gets what a section that runs a search calls to put text in the box and search it at once (E09-S08), or
    /// <see langword="null"/> where there is no box.
    /// </summary>
    public Action<string>? SearchFor { get; init; }

    /// <summary>
    /// Gets what a section calls to show a picture as the box's chip and search with it, or <see langword="null"/>.
    /// </summary>
    public Action<UseCases.Search.LoadReferenceImage.ReferenceImage>? SearchWithPicture { get; init; }

    /// <summary>
    /// Gets what a section calls to replace part of the box text (E09-S07): the start, the length of what goes and
    /// what comes instead. The caret goes behind the replacement, and the box keeps the focus. <see langword="null"/>
    /// where there is no box.
    /// </summary>
    public Action<int, int, string>? ReplaceText { get; init; }
}
