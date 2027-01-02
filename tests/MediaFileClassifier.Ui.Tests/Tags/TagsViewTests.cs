using MediaFileClassifier.Ui.Tests.Shortcuts;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Tags;

namespace MediaFileClassifier.Ui.Tests.Tags;

public class TagsViewTests
{
    [Fact]
    public Task Opening_ListsEveryTag_MostUsedFirst_WithItsCountsBySource() => TestApp.RunAsync(async () =>
    {
        using var bed = new TagsTestBed(
            TagsTestBed.Tag("sofa", 3, ai: 3),
            TagsTestBed.Tag("dog", 2310, ai: 2204, user: 180, file: 12, other: "собака"));

        await bed.ShowAsync();

        Assert.Equal(["dog", "sofa"], bed.Names());
        var dog = bed.Model.Rows[0];
        Assert.Equal($"dog, собака, {Format.Number(2310)} items, {Format.Number(2204)} from AI, 180 yours, 12 from files", dog.AutomationName);
        Assert.Equal("–", bed.Model.Rows[1].YoursText);
        Assert.Equal("Select dog", dog.SelectName);
        Assert.True(bed.Find<ListBox>("TagList").IsEffectivelyVisible);
    });

    [Fact]
    public Task Finding_MatchesEitherName_AndSaysWhenNothingDoes() => TestApp.RunAsync(async () =>
    {
        using var bed = new TagsTestBed(TagsTestBed.Tag("dog", 2, ai: 2, other: "собака"), TagsTestBed.Tag("sofa", 1, ai: 1));
        await bed.ShowAsync();

        bed.Model.SearchText = "бак";
        Assert.Equal(["dog"], bed.Names());
        Assert.Equal("1 tag", bed.Model.ResultText);

        bed.Model.SearchText = "cat";
        Dispatcher.UIThread.RunJobs();
        Assert.True(bed.Model.IsNothingFound);
        Assert.Equal("No tag matches \"cat\".", bed.Model.NothingFoundText);
        Assert.True(bed.Find<StackPanel>("NothingFound").IsEffectivelyVisible);

        bed.Model.ClearSearchCommand.Execute(null);
        Assert.Equal(["dog", "sofa"], bed.Names());
    });

    [Theory]
    [InlineData(TagSourceFilter.HasAi, "ai,both")]
    [InlineData(TagSourceFilter.HasYours, "both,mine")]
    [InlineData(TagSourceFilter.OnlyAi, "ai")]
    [InlineData(TagSourceFilter.OnlyYours, "mine")]
    [InlineData(TagSourceFilter.FromFiles, "file")]
    public Task TheSourceBox_KeepsTheTagsOfThatSource(TagSourceFilter filter, string expected) => TestApp.RunAsync(async () =>
    {
        using var bed = new TagsTestBed(
            TagsTestBed.Tag("ai", 1, ai: 1),
            TagsTestBed.Tag("both", 1, ai: 1, user: 1),
            TagsTestBed.Tag("file", 1, file: 1),
            TagsTestBed.Tag("mine", 1, user: 1));
        await bed.ShowAsync();

        bed.Model.SelectedSource = bed.Model.SourceOptions.Single(option => option.Value == filter);

        Assert.Equal(expected.Split(','), bed.Names().Order(StringComparer.Ordinal));
    });

    [Fact]
    public Task TheSort_IsRemembered_AndColumnHeadersSortToo() => TestApp.RunAsync(async () =>
    {
        using var bed = new TagsTestBed(TagsTestBed.Tag("b", 5, ai: 1), TagsTestBed.Tag("a", 1, ai: 9), TagsTestBed.Tag("c", 9, ai: 5));
        await bed.ShowAsync();
        Assert.Equal(["c", "b", "a"], bed.Names());

        bed.Model.SelectedSort = bed.Model.SortOptions[2];
        Assert.Equal(["a", "b", "c"], bed.Names());
        Assert.Equal("Name:asc", bed.Settings.Get(KnownSettings.TagsSort));

        bed.Model.SortByColumnCommand.Execute(TagColumn.Ai);
        Assert.Equal(["a", "c", "b"], bed.Names());
        Assert.Null(bed.Model.SelectedSort);
        Assert.Equal("AI", bed.Model.SortPlaceholder);

        bed.Model.SortByColumnCommand.Execute(TagColumn.Ai);
        Assert.Equal(["b", "c", "a"], bed.Names());

        bed.Model.Deactivate();
        await bed.Model.ActivateAsync();
        Assert.Equal(["b", "c", "a"], bed.Names());
    });

    [Fact]
    public Task Ticking_SurvivesAChangedSearch_AndTheBarSaysHowManyArentShown() => TestApp.RunAsync(async () =>
    {
        using var bed = new TagsTestBed(TagsTestBed.Tag("dog", 3), TagsTestBed.Tag("puppy", 2), TagsTestBed.Tag("sofa", 1));
        await bed.ShowAsync();

        bed.Model.Rows[0].IsTicked = true;
        Assert.Equal("1 tag selected", bed.Model.SelectionText);
        Assert.True(bed.Model.IsSingleSelection);

        bed.Model.Rows[1].IsTicked = true;
        bed.Model.SearchText = "dog";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("2 selected, 1 not shown", bed.Model.SelectionText);
        Assert.False(bed.Model.IsSingleSelection);
        Assert.True(bed.Find<Border>("SelectionBar").IsEffectivelyVisible);

        bed.Model.ClearSelectionCommand.Execute(null);
        bed.Model.SearchText = string.Empty;
        Assert.All(bed.Model.Rows, row => Assert.False(row.IsTicked));
        Assert.False(bed.Model.HasSelection);
    });

    [Fact]
    public Task TheKeyboard_TicksExtendsAndShowsItems() => TestApp.RunAsync(async () =>
    {
        using var bed = new TagsTestBed(TagsTestBed.Tag("dog", 3), TagsTestBed.Tag("puppy", 2), TagsTestBed.Tag("sofa", 1));
        await bed.ShowAsync();
        var list = bed.Find<ListBox>("TagList");
        bed.Model.CurrentRow = bed.Model.Rows[0];
        Dispatcher.UIThread.RunJobs();
        list.ContainerFromIndex(0)!.Focus();

        Press(bed, Key.Space);
        Assert.True(bed.Model.Rows[0].IsTicked);

        Press(bed, Key.Down, RawInputModifiers.Shift);
        Assert.Equal(2, bed.Model.Ticked.Count);

        Press(bed, Key.A, RawInputModifiers.Control);
        Assert.Equal(3, bed.Model.Ticked.Count);

        Press(bed, Key.Escape);
        Assert.Empty(bed.Model.Ticked);

        Press(bed, Key.Enter);
        Assert.Equal(["puppy"], bed.Navigator.Shown);
    });

    [Fact]
    public Task TheList_KeepsDelete_AgainstAGeneralShortcut() => TestApp.RunAsync(async () =>
    {
        using var bed = new TagsTestBed(TagsTestBed.Tag("dog", 3));
        await bed.ShowAsync();
        var ran = KeyProbe.Attach(TopLevel.GetTopLevel(bed.Find<ListBox>("TagList"))!, KeyProbe.Chord(PhysicalKey.Delete), KeyProbe.Chord(PhysicalKey.Q));
        bed.Find<ListBox>("TagList").ContainerFromIndex(0)!.Focus();

        bed.Window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        bed.Window.KeyPressQwerty(PhysicalKey.Q, RawInputModifiers.None);

        Assert.Equal([KeyProbe.Chord(PhysicalKey.Q)], ran);
    });

    [Fact]
    public Task TheTickAllBox_TicksWhatIsShown() => TestApp.RunAsync(async () =>
    {
        using var bed = new TagsTestBed(TagsTestBed.Tag("dog", 3), TagsTestBed.Tag("sofa", 1));
        await bed.ShowAsync();
        var box = bed.Find<CheckBox>("TickAllBox");
        bed.Model.SearchText = "do";

        box.IsChecked = true;
        box.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        bed.Model.SearchText = string.Empty;

        Assert.Equal("1 tag selected", bed.Model.SelectionText);
        Assert.Null(box.IsChecked);
    });

    [Fact]
    public Task ChangedItems_ReadTheListAgain_AtMostOnceASecond_KeepingTheTicks() => TestApp.RunAsync(async () =>
    {
        using var bed = new TagsTestBed(TagsTestBed.Tag("dog", 3), TagsTestBed.Tag("sofa", 1));
        await bed.ShowAsync();
        bed.Model.Rows[1].IsTicked = true;
        bed.Sender.Tags = [TagsTestBed.Tag("dog", 4), TagsTestBed.Tag("sofa", 1), TagsTestBed.Tag("cat", 2)];

        bed.Items.RaiseChanged();
        bed.Items.RaiseChanged();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, bed.Sender.Reads);

        bed.Clock.Advance(TimeSpan.FromSeconds(1));
        await TestWait.UntilAsync(() => bed.Model.Rows.Count == 3, () => string.Join(',', bed.Names()));

        Assert.Equal(2, bed.Sender.Reads);
        Assert.Equal(["sofa"], bed.Model.Ticked.Select(tag => tag.Value));
        Assert.True(bed.Model.Rows.Single(row => row.Name == "sofa").IsTicked);
    });

    [Fact]
    public Task Leaving_StopsFollowingTheItems() => TestApp.RunAsync(async () =>
    {
        using var bed = new TagsTestBed(TagsTestBed.Tag("dog", 3));
        await bed.ShowAsync();
        Assert.True(bed.Items.IsFollowed);

        bed.Model.Deactivate();

        Assert.False(bed.Items.IsFollowed);
        Assert.Empty(bed.Model.Rows);
    });

    [Fact]
    public Task ALibraryWithoutTags_SaysSo() => TestApp.RunAsync(async () =>
    {
        using var bed = new TagsTestBed();

        await bed.ShowAsync();

        Assert.True(bed.Model.HasNoTags);
        Assert.True(bed.Find<StackPanel>("Empty").IsEffectivelyVisible);
    });

    [Fact]
    public Task AReadThatFails_OffersToTryAgain() => TestApp.RunAsync(async () =>
    {
        using var bed = new TagsTestBed(TagsTestBed.Tag("dog", 3));
        bed.Sender.Error = new IOException("gone");
        await bed.ShowAsync();
        Assert.True(bed.Find<StackPanel>("Failed").IsEffectivelyVisible);

        bed.Sender.Error = null;
        await bed.Model.RetryCommand.ExecuteAsync(null);

        Assert.False(bed.Model.HasFailed);
        Assert.Equal(["dog"], bed.Names());
    });

    [Fact]
    public Task ThousandsOfTags_AreVirtualised() => TestApp.RunAsync(async () =>
    {
        using var bed = new TagsTestBed([.. Enumerable.Range(0, 5000).Select(index => TagsTestBed.Tag($"tag{index}", index))]);

        await bed.ShowAsync();

        var rows = bed.Find<ListBox>("TagList").GetVisualDescendants().OfType<ListBoxItem>().Count();
        Assert.InRange(rows, 1, 100);
    });

    [Fact]
    public Task ANarrowWindow_PutsTheCountsUnderTheName() => TestApp.RunAsync(async () =>
    {
        using var bed = new TagsTestBed(TagsTestBed.Tag("dog", 412, ai: 409, user: 3));
        bed.Window.Width = 500;

        await bed.ShowAsync();

        Assert.Contains("Narrow", bed.View.Classes);
        Assert.Equal("412 items · 409 AI · 3 yours", bed.Model.Rows[0].NarrowText);
    });

    private static void Press(TagsTestBed bed, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        bed.Window.KeyPress(key, modifiers, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }
}
