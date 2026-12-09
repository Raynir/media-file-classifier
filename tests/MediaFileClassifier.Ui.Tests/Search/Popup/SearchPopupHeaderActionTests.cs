using Avalonia.Input;
using MediaFileClassifier.Ui.Search.Popup;

namespace MediaFileClassifier.Ui.Tests.Search.Popup;

/// <summary>
/// Tests for what the Recent section added to the popup host (E09-S08): a header action that is the first keyboard stop
/// of its section, removing a row by its button, and telling sections when the popup closes.
/// </summary>
public sealed class SearchPopupHeaderActionTests
{
    private static readonly SearchPopupContext Empty = new(string.Empty, 0);

    [Fact]
    public void HeaderWithAnAction_IsTheFirstStopOfItsSection_ThatEnterRuns()
    {
        var recent = new FakeSearchPopupSection(SearchPopupOrder.Recent, "Recent", "r1", "r2") { HeaderActionText = "Clear all" };
        var host = new SearchPopupViewModel([recent]);
        host.Update(Empty);
        host.SetBoxFocus(true);

        Assert.Equal(3, host.RowCount);
        Assert.True(host.HandleKey(Key.Down, KeyModifiers.None));
        Assert.True(host.Highlighted!.HasHeaderAction);
        Assert.Equal("Clear all", host.Highlighted.HeaderAction);
        Assert.Equal("Clear all", host.Highlighted.AutomationName);

        Assert.True(host.HandleKey(Key.Enter, KeyModifiers.None));

        Assert.Equal(1, recent.HeaderActionRuns);
        Assert.Empty(recent.Activated);
        Assert.True(host.IsOpen);
    }

    [Fact]
    public void Down_MovesFromTheHeaderAction_ToTheRows_AndUpFromTheFirstRowReachesTheAction()
    {
        var recent = new FakeSearchPopupSection(SearchPopupOrder.Recent, "Recent", "r1") { HeaderActionText = "Clear all" };
        var host = new SearchPopupViewModel([recent]);
        host.SetBoxFocus(true);
        host.Open();

        host.HandleKey(Key.Down, KeyModifiers.None);
        host.HandleKey(Key.Down, KeyModifiers.None);
        Assert.Equal("r1", host.Highlighted!.Text);

        host.HandleKey(Key.Up, KeyModifiers.None);
        Assert.True(host.Highlighted!.HasHeaderAction);
    }

    [Fact]
    public void ClickingTheHeaderAction_RunsIt_AndAfterCloseClosesThePopup()
    {
        var recent = new FakeSearchPopupSection(SearchPopupOrder.Recent, "Recent", "r1") { HeaderActionText = "Clear all", AfterHeaderAction = SearchPopupAfter.Close };
        var host = new SearchPopupViewModel([recent]);
        host.SetBoxFocus(true);
        host.Open();

        host.Activate(host.Items.Single(item => item.IsHeader));

        Assert.Equal(1, recent.HeaderActionRuns);
        Assert.False(host.IsOpen);
    }

    [Fact]
    public void HeaderWithoutAnAction_IsNotAStop_AndDeleteOnItDoesNothing()
    {
        var recent = new FakeSearchPopupSection(SearchPopupOrder.Recent, "Recent", "r1") { RowsCanBeRemoved = true };
        var host = new SearchPopupViewModel([recent]);
        host.SetBoxFocus(true);
        host.Open();

        Assert.Equal(1, host.RowCount);
        Assert.False(host.Items.Single(item => item.IsHeader).HasHeaderAction);
        Assert.False(host.HandleKey(Key.Delete, KeyModifiers.None));
    }

    [Fact]
    public void Remove_ByTheRowsButton_RemovesWithoutNeedingTheHighlight()
    {
        var recent = new FakeSearchPopupSection(SearchPopupOrder.Recent, "Recent", "r1", "r2") { RowsCanBeRemoved = true };
        var host = new SearchPopupViewModel([recent]);
        host.SetBoxFocus(true);
        host.Open();

        host.Remove(host.Items.Single(item => item.IsRow && item.Text == "r2"));

        Assert.Equal(["r2"], recent.Removed);
        Assert.Equal(["Recent", "r1"], host.Items.Select(item => item.Text));
    }

    [Fact]
    public void Remove_ByTheRowsButton_DoesNotHighlightARow()
    {
        var recent = new FakeSearchPopupSection(SearchPopupOrder.Recent, "Recent", "r1", "r2") { RowsCanBeRemoved = true };
        var host = new SearchPopupViewModel([recent]);
        host.SetBoxFocus(true);
        host.Open();
        Assert.Null(host.Highlighted);

        host.Remove(host.Items.Single(item => item.IsRow && item.Text == "r1"));

        Assert.Null(host.Highlighted);
    }

    [Fact]
    public void Remove_OfARowThatCantBeRemoved_DoesNothing()
    {
        var recent = new FakeSearchPopupSection(SearchPopupOrder.Recent, "Recent", "r1");
        var host = new SearchPopupViewModel([recent]);
        host.SetBoxFocus(true);
        host.Open();

        host.Remove(host.Items.Single(item => item.IsRow));

        Assert.Empty(recent.Removed);
    }

    [Fact]
    public void ClosingAnOpenPopup_TellsEverySection_ButAClosedOneIsNotToldAgain()
    {
        var recent = new FakeSearchPopupSection(SearchPopupOrder.Recent, "Recent", "r1");
        var host = new SearchPopupViewModel([recent]);
        host.SetBoxFocus(true);
        host.Open();

        host.Close();
        host.Close();

        Assert.Equal(1, recent.ClosedCount);
    }
}
