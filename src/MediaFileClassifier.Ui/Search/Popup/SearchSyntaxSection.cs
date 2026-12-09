using Avalonia;
using Avalonia.Media;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Search.Popup;

/// <summary>
/// The footer row "Search syntax" of the popup and the help panel it opens (E09-S10-T04, D790): every operator with
/// one example. A row of the panel inserts its example at the caret. The "?" button and the notice bar's "Syntax help"
/// open the same panel. The footer never opens the popup alone (D772).
/// </summary>
/// <param name="localizer">UI strings.</param>
public sealed class SearchSyntaxSection(Localizer localizer) : ISearchPopupSection
{
    /// <inheritdoc />
    public int Order => SearchPopupOrder.Footer;

    /// <inheritdoc />
    public string Header => string.Empty;

    /// <inheritdoc />
    public SearchPopupMode Modes => SearchPopupMode.Any;

    /// <inheritdoc />
    public bool OpensPopup => false;

    /// <inheritdoc />
    public SearchPopupPanel? Panel => new(
        localizer.Get("SearchSyntax_Button"),
        localizer.Get("SearchSyntax_Intro"),
        [
            Example("\"red car\"", "\"red car\"", "SearchSyntax_Phrase"),
            Example("-cat", "-cat", "SearchSyntax_Exclude"),
            Example("tag:beach", "tag:beach", "SearchSyntax_Tag"),
            Example("type:video", "type:video", "SearchSyntax_Type"),
            Example("format:png", "format:png", "SearchSyntax_Format"),
            Example("folder:Holidays", "folder:Holidays", "SearchSyntax_Folder"),
            Example("collection:Wedding", "collection:Wedding", "SearchSyntax_Collection"),
            Example("favorite:yes", "favorite:yes", "SearchSyntax_Favorite"),
            Example("after:2023  before:2024-05", "after:2023 before:2024-05", "SearchSyntax_Dates"),
            Example("filename:  ocr:  text:", "filename:", "SearchSyntax_Fields"),
        ],
        localizer.Get("SearchSyntax_Quotes"));

    /// <inheritdoc />
    public IReadOnlyList<SearchPopupRow> GetRows(SearchPopupContext context) =>
    [
        new SearchPopupRow { Text = localizer.Get("SearchSyntax_Button"), Icon = HelpIcon, AutomationName = localizer.Get("SearchSyntax_Button") },
    ];

    /// <inheritdoc />
    public SearchPopupAfter Activate(SearchPopupRow row, SearchPopupContext context) => SearchPopupAfter.ShowPanel;

    private static Geometry? HelpIcon => Application.Current?.TryGetResource("Icon.Help", null, out var resource) == true ? resource as Geometry : null;

    private SearchPopupRow Example(string shown, string insert, string meaningKey)
    {
        var meaning = localizer.Get(meaningKey);
        return new SearchPopupRow
        {
            Text = shown,
            Caption = meaning,
            Payload = insert,
            AutomationName = localizer.Format("SearchSyntax_RowName", shown, meaning),
        };
    }
}
