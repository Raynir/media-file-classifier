using MediaFileClassifier.Ui.Search.Popup;

namespace MediaFileClassifier.Ui.Tests.Search.Popup;

/// <summary>
/// A section for the popup tests: fixed rows per mode, and a record of what was chosen and removed.
/// </summary>
internal sealed class FakeSearchPopupSection(int order, string header, params string[] rows) : ISearchPopupSection
{
    public int Order => order;

    public string Header => header;

    public SearchPopupMode Modes { get; init; } = SearchPopupMode.Any;

    public bool OpensPopup { get; init; } = true;

    public bool RowsCanBeRemoved { get; init; }

    public bool Throws { get; init; }

    public string? HeaderActionText { get; init; }

    public SearchPopupAfter AfterHeaderAction { get; init; } = SearchPopupAfter.Refresh;

    public int HeaderActionRuns { get; private set; }

    public int ClosedCount { get; private set; }

    public string? HeaderAction => HeaderActionText;

    public SearchPopupAfter RunHeaderAction()
    {
        HeaderActionRuns++;
        return AfterHeaderAction;
    }

    public void Closed() => ClosedCount++;

    public SearchPopupAfter AfterActivate { get; init; } = SearchPopupAfter.Close;

    public List<string> Activated { get; } = [];

    public List<string> Removed { get; } = [];

    public List<SearchPopupContext> Asked { get; } = [];

    public List<string> Rows { get; } = [.. rows];

    public IReadOnlyList<SearchPopupRow> GetRows(SearchPopupContext context)
    {
        Asked.Add(context);
        return Throws
            ? throw new InvalidOperationException("The section failed.")
            : [.. Rows.Select(text => new SearchPopupRow { Text = text, CanRemove = RowsCanBeRemoved, Payload = text })];
    }

    public SearchPopupAfter Activate(SearchPopupRow row, SearchPopupContext context)
    {
        Activated.Add(row.Text);
        return AfterActivate;
    }

    public void Remove(SearchPopupRow row)
    {
        Removed.Add(row.Text);
        Rows.Remove(row.Text);
    }
}
