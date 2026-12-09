namespace MediaFileClassifier.Ui.Search.Popup;

/// <summary>
/// A panel a section can show in the popup in place of the list (E09-S10, the syntax help): a title, an intro, rows to
/// pick from and a note. Choosing a row inserts its <see cref="SearchPopupRow.Payload"/> (a string) in the box at the
/// caret, with a space after it; the popup then closes.
/// </summary>
/// <param name="Title">The title.</param>
/// <param name="Intro">The line under the title, or empty for none.</param>
/// <param name="Rows">The rows: <see cref="SearchPopupRow.Text"/> is the example shown,
/// <see cref="SearchPopupRow.Caption"/> says what it means, and <see cref="SearchPopupRow.Payload"/> is the text to insert.</param>
/// <param name="Note">The line under the rows, or empty for none.</param>
public sealed record SearchPopupPanel(string Title, string Intro, IReadOnlyList<SearchPopupRow> Rows, string Note);
