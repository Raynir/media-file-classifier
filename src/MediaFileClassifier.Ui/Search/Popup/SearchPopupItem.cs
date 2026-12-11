using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MediaFileClassifier.Ui.Search.Popup;

/// <summary>
/// One line of the popup as drawn: a section header, a row or a separator. The host builds them; sections don't.
/// </summary>
public sealed partial class SearchPopupItem : ObservableObject
{
    internal SearchPopupItem(SearchPopupItemKind kind, string text = "", ISearchPopupSection? section = null, SearchPopupRow? row = null, bool isPanel = false, string? headerAction = null)
    {
        IsPanel = isPanel;
        Kind = kind;
        Text = text;
        Section = section;
        Row = row;
        HeaderAction = headerAction;
    }

    /// <summary>
    /// Gets what the line is.
    /// </summary>
    public SearchPopupItemKind Kind { get; }

    /// <summary>
    /// Gets the header text, or the row's primary text.
    /// </summary>
    public string Text { get; }

    /// <summary>
    /// Gets the section that owns the line, or <see langword="null"/> for a separator.
    /// </summary>
    public ISearchPopupSection? Section { get; }

    /// <summary>
    /// Gets the row, or <see langword="null"/> for a header or separator.
    /// </summary>
    public SearchPopupRow? Row { get; }

    /// <summary>
    /// Gets the text of the header's action ("Clear all"), or <see langword="null"/> for none.
    /// </summary>
    public string? HeaderAction { get; }

    /// <summary>
    /// Gets a value indicating whether the line is a header with an action: it is a stop of the highlight.
    /// </summary>
    public bool HasHeaderAction => IsHeader && HeaderAction is not null;

    /// <summary>
    /// Gets a value indicating whether the row is shown dimmed.
    /// </summary>
    public bool IsDimmed => Row?.IsDimmed ?? false;

    /// <summary>
    /// Gets the tooltip of the row's trailing text, or <see langword="null"/>.
    /// </summary>
    public string? TrailingTooltip => Row?.TrailingTooltip;

    /// <summary>
    /// Gets a value indicating whether the row has a remove button.
    /// </summary>
    public bool CanRemove => Row?.CanRemove ?? false;

    /// <summary>
    /// Gets the tooltip of the remove button, or <see langword="null"/>.
    /// </summary>
    public string? RemoveTooltip => Row?.RemoveTooltip;

    /// <summary>
    /// Gets a value indicating whether the line is a section header.
    /// </summary>
    public bool IsHeader => Kind == SearchPopupItemKind.Header;

    /// <summary>
    /// Gets a value indicating whether the line is a row of a list.
    /// </summary>
    public bool IsRow => Kind == SearchPopupItemKind.Row && !IsPanel;

    /// <summary>
    /// Gets a value indicating whether the line is a row of a <see cref="SearchPopupPanel"/>.
    /// </summary>
    public bool IsPanel { get; }

    /// <summary>
    /// Gets the row's caption for a panel row, which shows it as the meaning after the text.
    /// </summary>
    public string Meaning => Row?.Caption ?? string.Empty;

    /// <summary>
    /// Gets a value indicating whether the line is a separator.
    /// </summary>
    public bool IsSeparator => Kind == SearchPopupItemKind.Separator;

    /// <summary>
    /// Gets the row's caption, or <see langword="null"/>.
    /// </summary>
    public string? Caption => Row?.Caption;

    /// <summary>
    /// Gets the row's trailing text, or <see langword="null"/>.
    /// </summary>
    public string? Trailing => Row?.Trailing;

    /// <summary>
    /// Gets the row's icon, or <see langword="null"/>.
    /// </summary>
    public Geometry? Icon => Row?.Icon;

    /// <summary>
    /// Gets what a screen reader says for the line.
    /// </summary>
    public string AutomationName => Row?.AutomationName ?? (HasHeaderAction ? HeaderAction! : Text);

    /// <summary>
    /// Gets or sets a value indicating whether the keyboard highlight is on the row.
    /// </summary>
    [ObservableProperty]
    public partial bool IsHighlighted { get; set; }
}

/// <summary>
/// The kinds of line in the popup.
/// </summary>
public enum SearchPopupItemKind
{
    /// <summary>
    /// A section header; it is never highlighted.
    /// </summary>
    Header,

    /// <summary>
    /// A row.
    /// </summary>
    Row,

    /// <summary>
    /// The line before the footer sections.
    /// </summary>
    Separator,
}
