using Avalonia.Input;
using MediaFileClassifier.Ui.Search.Popup;

namespace MediaFileClassifier.Ui.Tests.Search.Popup;

/// <summary>
/// Tests for the search popup host and its section contract (MFC-1140, D770 to D772), with a fake section.
/// </summary>
public sealed class SearchPopupViewModelTests
{
    private static readonly SearchPopupContext Typed = new("be", 2);

    [Fact]
    public void Update_SectionsShowInOrder_EachUnderItsHeader()
    {
        var saved = new FakeSearchPopupSection(SearchPopupOrder.Saved, "Saved", "s1");
        var recent = new FakeSearchPopupSection(SearchPopupOrder.Recent, "Recent", "r1", "r2");
        var host = Host(saved, recent);

        host.Update(Typed);

        Assert.True(host.IsOpen);
        Assert.Equal(["Recent", "r1", "r2", "Saved", "s1"], host.Items.Select(item => item.Text));
        Assert.Equal([false, true, true, false, true], host.Items.Select(item => item.IsRow));
        Assert.Equal(3, host.RowCount);
    }

    [Theory]
    [InlineData(SearchPopupMode.Empty, "", true)]
    [InlineData(SearchPopupMode.Empty, "be", false)]
    [InlineData(SearchPopupMode.Typing, "", false)]
    [InlineData(SearchPopupMode.Typing, "be", true)]
    [InlineData(SearchPopupMode.Any, "", true)]
    [InlineData(SearchPopupMode.Any, "be", true)]
    public void Update_ShowsASectionOnlyInItsModes(SearchPopupMode modes, string text, bool shown)
    {
        var section = new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a") { Modes = modes };
        var host = Host(section);

        host.Update(new SearchPopupContext(text, text.Length));

        Assert.Equal(shown, host.IsOpen);
        Assert.Equal(shown, section.Asked.Count > 0);
    }

    [Fact]
    public void Update_PassesTheTextAndCaretToTheSection()
    {
        var section = new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a");

        Host(section).Update(new SearchPopupContext("sunset be", 9));

        Assert.Equal(new SearchPopupContext("sunset be", 9), Assert.Single(section.Asked));
    }

    [Fact]
    public void Update_NoSectionHasRows_NoPopup()
    {
        var host = Host(new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags"));

        host.Update(Typed);

        Assert.False(host.IsOpen);
        Assert.Empty(host.Items);
    }

    [Fact]
    public void Update_RowsRunOut_ClosesThePopup()
    {
        var section = new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a");
        var host = Host(section);
        host.Update(Typed);

        section.Rows.Clear();
        host.Update(Typed);

        Assert.False(host.IsOpen);
    }

    [Fact]
    public void Update_BoxWithoutFocus_StaysClosed()
    {
        var host = new SearchPopupViewModel([new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a")]);

        host.Update(Typed);

        Assert.False(host.IsOpen);
    }

    [Fact]
    public void SetBoxFocus_EmptyBox_OpensForTheEmptySections_AndLosingFocusCloses()
    {
        var host = new SearchPopupViewModel([new FakeSearchPopupSection(SearchPopupOrder.Recent, "Recent", "r1") { Modes = SearchPopupMode.Empty }]);

        host.SetBoxFocus(true);
        Assert.True(host.IsOpen);

        host.SetBoxFocus(false);
        Assert.False(host.IsOpen);
    }

    [Fact]
    public void SetBoxFocus_BoxWithText_DoesNotOpen()
    {
        var host = new SearchPopupViewModel([new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a")]) { ContextSource = () => Typed };

        host.SetBoxFocus(true);

        Assert.False(host.IsOpen);
    }

    [Fact]
    public void Footer_ShowsAfterASeparator_OnlyWhileAnotherSectionHasRows()
    {
        var footer = new FakeSearchPopupSection(SearchPopupOrder.Footer, string.Empty, "Search syntax") { OpensPopup = false };
        var recent = new FakeSearchPopupSection(SearchPopupOrder.Recent, "Recent", "r1");
        var host = Host(recent, footer);

        host.Update(Typed);
        Assert.Equal([SearchPopupItemKind.Header, SearchPopupItemKind.Row, SearchPopupItemKind.Separator, SearchPopupItemKind.Row], host.Items.Select(item => item.Kind));
        Assert.Equal("Search syntax", host.Items[^1].Text);

        recent.Rows.Clear();
        host.Update(Typed);
        Assert.False(host.IsOpen);
    }

    [Fact]
    public void Down_ClosedPopup_OpensAndHighlightsTheFirstRow()
    {
        var host = Host(new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a", "b"));

        Assert.True(host.HandleKey(Key.Down, KeyModifiers.None));

        Assert.True(host.IsOpen);
        Assert.Equal("a", host.Highlighted?.Text);
    }

    [Fact]
    public void Up_ClosedPopup_OpensAndHighlightsTheLastRow()
    {
        var host = Host(new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a", "b"));

        Assert.True(host.HandleKey(Key.Up, KeyModifiers.None));

        Assert.Equal("b", host.Highlighted?.Text);
    }

    [Fact]
    public void AltDown_OpensWithoutHighlight()
    {
        var host = Host(new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a"));

        Assert.True(host.HandleKey(Key.Down, KeyModifiers.Alt));

        Assert.True(host.IsOpen);
        Assert.Null(host.Highlighted);
    }

    [Fact]
    public void ArrowKeys_NothingToShow_LeaveTheKeyToTheBox()
    {
        var host = Host(new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags"));

        Assert.False(host.HandleKey(Key.Down, KeyModifiers.None));
        Assert.False(host.HandleKey(Key.Up, KeyModifiers.None));
        Assert.False(host.IsOpen);
    }

    [Fact]
    public void Down_MovesAcrossSections_SkipsHeaders_AndWrapsThroughTheBox()
    {
        var host = Host(
            new FakeSearchPopupSection(SearchPopupOrder.Recent, "Recent", "r1", "r2"),
            new FakeSearchPopupSection(SearchPopupOrder.Saved, "Saved", "s1"));
        host.Update(Typed);

        var seen = new List<string?>();
        for (var i = 0; i < 5; i++)
        {
            Assert.True(host.HandleKey(Key.Down, KeyModifiers.None));
            seen.Add(host.Highlighted?.Text);
        }

        // Past the last row the highlight goes back to the box (none), then starts again.
        Assert.Equal(["r1", "r2", "s1", null, "r1"], seen);
    }

    [Fact]
    public void Up_MovesBackAcrossSections_AndFromTheFirstRowWrapsToTheLast()
    {
        var host = Host(
            new FakeSearchPopupSection(SearchPopupOrder.Recent, "Recent", "r1"),
            new FakeSearchPopupSection(SearchPopupOrder.Saved, "Saved", "s1", "s2"));
        host.Update(Typed);

        var seen = new List<string?>();
        for (var i = 0; i < 5; i++)
        {
            host.HandleKey(Key.Up, KeyModifiers.None);
            seen.Add(host.Highlighted?.Text);
        }

        Assert.Equal(["s2", "s1", "r1", "s2", "s1"], seen);
    }

    [Fact]
    public void Update_SameRowsAgain_KeepsTheHighlightOnTheRow()
    {
        var host = Host(new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a", "b"));
        host.Update(Typed);
        host.HandleKey(Key.Down, KeyModifiers.None);
        host.HandleKey(Key.Down, KeyModifiers.None);

        host.Update(new SearchPopupContext("be", 1));

        Assert.Equal("b", host.Highlighted?.Text);
    }

    [Fact]
    public void Highlight_IsOnOneRowOnly()
    {
        var host = Host(new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a", "b"));
        host.Update(Typed);

        host.HandleKey(Key.Down, KeyModifiers.None);
        host.HandleKey(Key.Down, KeyModifiers.None);

        Assert.Equal(["b"], host.Items.Where(item => item.IsHighlighted).Select(item => item.Text));
    }

    [Fact]
    public void Enter_OnAHighlightedRow_ActivatesItInItsSection_ClosesAndHandsTheFocusBack()
    {
        var recent = new FakeSearchPopupSection(SearchPopupOrder.Recent, "Recent", "r1");
        var saved = new FakeSearchPopupSection(SearchPopupOrder.Saved, "Saved", "s1");
        var host = Host(recent, saved);
        var activated = 0;
        host.Activated += (_, _) => activated++;
        host.Update(Typed);
        host.HandleKey(Key.Down, KeyModifiers.None);
        host.HandleKey(Key.Down, KeyModifiers.None);

        Assert.True(host.HandleKey(Key.Enter, KeyModifiers.None));

        Assert.Empty(recent.Activated);
        Assert.Equal(["s1"], saved.Activated);
        Assert.False(host.IsOpen);
        Assert.Equal(1, activated);
    }

    [Fact]
    public void Enter_WithoutHighlight_ClosesAndLeavesTheKeyToTheBoxSoItSearches()
    {
        var section = new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a");
        var host = Host(section);
        host.Update(Typed);

        Assert.False(host.HandleKey(Key.Enter, KeyModifiers.None));

        Assert.False(host.IsOpen);
        Assert.Empty(section.Activated);
    }

    [Fact]
    public void Activate_ARowThatAsksForARefresh_AsksTheSectionsAgainAndStaysOpenWhileTheyHaveRows()
    {
        var section = new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a", "b") { AfterActivate = SearchPopupAfter.Refresh };
        var host = Host(section);
        host.Update(Typed);

        host.Activate(host.Items[1]);

        Assert.True(host.IsOpen);
        Assert.Equal(2, section.Asked.Count);

        section.Rows.Clear();
        host.Activate(host.Items[1]);
        Assert.False(host.IsOpen);
    }

    [Fact]
    public void Activate_AClickedRow_ActivatesIt()
    {
        var section = new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a", "b");
        var host = Host(section);
        host.Update(Typed);

        host.Activate(host.Items[2]);

        Assert.Equal(["b"], section.Activated);
        Assert.False(host.IsOpen);
    }

    [Fact]
    public void Escape_OpenPopup_ClosesIt_AndWithItClosedLeavesTheKeyToTheBox()
    {
        var host = Host(new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a"));
        host.Update(Typed);

        Assert.True(host.HandleKey(Key.Escape, KeyModifiers.None));
        Assert.False(host.IsOpen);

        Assert.False(host.HandleKey(Key.Escape, KeyModifiers.None));
    }

    [Fact]
    public void Tab_ClosesThePopup_AndNeverAcceptsTheHighlight()
    {
        var section = new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a");
        var host = Host(section);
        host.Update(Typed);
        host.HandleKey(Key.Down, KeyModifiers.None);

        Assert.False(host.HandleKey(Key.Tab, KeyModifiers.None));

        Assert.False(host.IsOpen);
        Assert.Empty(section.Activated);
    }

    [Fact]
    public void Delete_OnARemovableRow_RemovesItAndKeepsTheHighlightNearby()
    {
        var section = new FakeSearchPopupSection(SearchPopupOrder.Recent, "Recent", "r1", "r2", "r3") { RowsCanBeRemoved = true };
        var host = Host(section);
        host.Update(Typed);
        host.HandleKey(Key.Down, KeyModifiers.None);
        host.HandleKey(Key.Down, KeyModifiers.None);

        Assert.True(host.HandleKey(Key.Delete, KeyModifiers.None));

        Assert.Equal(["r2"], section.Removed);
        Assert.Equal(["r1", "r3"], host.Items.Where(item => item.IsRow).Select(item => item.Text));
        Assert.Equal("r3", host.Highlighted?.Text);
    }

    [Fact]
    public void Delete_OnARowThatCannotBeRemoved_OrWithoutHighlight_LeavesTheKeyToTheBox()
    {
        var section = new FakeSearchPopupSection(SearchPopupOrder.Saved, "Saved", "s1");
        var host = Host(section);
        host.Update(Typed);

        Assert.False(host.HandleKey(Key.Delete, KeyModifiers.None));
        host.HandleKey(Key.Down, KeyModifiers.None);
        Assert.False(host.HandleKey(Key.Delete, KeyModifiers.None));

        Assert.Empty(section.Removed);
    }

    [Theory]
    [InlineData(Key.Home)]
    [InlineData(Key.End)]
    [InlineData(Key.Left)]
    [InlineData(Key.Right)]
    [InlineData(Key.A)]
    public void OtherKeys_StayWithTheBox(Key key)
    {
        var host = Host(new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a"));
        host.Update(Typed);

        Assert.False(host.HandleKey(key, KeyModifiers.None));

        Assert.True(host.IsOpen);
    }

    [Fact]
    public void Update_ASectionThatFails_IsLeftOutAndTheOthersStillShow()
    {
        var host = Host(
            new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a") { Throws = true },
            new FakeSearchPopupSection(SearchPopupOrder.Saved, "Saved", "s1"));

        host.Update(Typed);

        Assert.Equal(["Saved", "s1"], host.Items.Select(item => item.Text));
    }

    [Fact]
    public void Close_ClearsTheHighlight()
    {
        var host = Host(new FakeSearchPopupSection(SearchPopupOrder.Tags, "Tags", "a"));
        host.Update(Typed);
        host.HandleKey(Key.Down, KeyModifiers.None);

        host.Close();

        Assert.Null(host.Highlighted);
        Assert.False(host.IsOpen);
    }

    private static SearchPopupViewModel Host(params ISearchPopupSection[] sections)
    {
        var host = new SearchPopupViewModel(sections) { ContextSource = () => Typed };
        host.SetBoxFocus(true);
        return host;
    }
}
