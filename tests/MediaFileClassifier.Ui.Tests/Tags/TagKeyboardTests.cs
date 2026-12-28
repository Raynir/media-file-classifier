using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.ViewModels.Tags;

namespace MediaFileClassifier.Ui.Tests.Tags;

/// <summary>
/// Tests for where the keyboard focus goes on the three tabs of the Tags page (E07-S05).
/// </summary>
public sealed class TagKeyboardTests
{
    [Theory]
    [InlineData(TagPageTab.Tags, "FindBox")]
    [InlineData(TagPageTab.Rules, "FindRuleBox")]
    public Task ThePage_OpensInTheFindBoxOfItsTab(int tab, string box) => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        bed.Model.SelectedTab = tab;

        await ShowAsync(bed);

        Assert.Equal(box, Focused(bed)?.Name);
    });

    [Fact]
    public Task ThePage_OpenedOnChanges_FocusesTheNewestChange_AndTabReachesItsUndo() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        bed.Sender.Operations.Add(Change());
        bed.Sender.Operations.Add(Change());
        bed.Model.SelectedTab = TagPageTab.Changes;

        await ShowAsync(bed);

        var item = Assert.IsType<ListBoxItem>(Focused(bed));
        Assert.Same(bed.Model.Changes.Rows[0], item.DataContext);

        Press(bed, PhysicalKey.Tab);

        var undo = Assert.IsType<Button>(Focused(bed));
        Assert.Contains("UndoChange", undo.Classes);
        Assert.Same(bed.Model.Changes.Rows[0], undo.DataContext);
    });

    [Fact]
    public Task ThePage_OpenedOnChangesWithNone_FocusesItsHeader() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        bed.Model.SelectedTab = TagPageTab.Changes;

        await ShowAsync(bed);

        Assert.Equal("ChangesTab", Focused(bed)?.Name);
    });

    [Fact]
    public Task ShowChanges_OnTheOpenPage_FocusesTheNewestChange() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        bed.Sender.Operations.Add(Change());
        await ShowAsync(bed);

        bed.Model.ShowChanges();
        Dispatcher.UIThread.RunJobs();

        Assert.Same(bed.Model.Changes.Rows[0], Assert.IsType<ListBoxItem>(Focused(bed)).DataContext);
    });

    [Fact]
    public Task CtrlF_ReturnsToTheFindBoxOfTheShownTab() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        bed.Sender.Rules.Add(new TagRule(TagName.From("doggy"), TagName.From("dog"), DateTimeOffset.UnixEpoch));
        await ShowAsync(bed);

        bed.Model.SelectedTab = TagPageTab.Rules;
        Dispatcher.UIThread.RunJobs();
        bed.View.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "BlockTagButton").Focus();
        Press(bed, PhysicalKey.F, RawInputModifiers.Control);

        Assert.Equal("FindRuleBox", Focused(bed)?.Name);
    });

    [Fact]
    public Task Tab_GoesFromFindThroughSourceAndSortToTheList() => TestApp.RunAsync(async () =>
    {
        using var bed = Bed();
        await ShowAsync(bed);

        var stops = new List<string>();
        for (var i = 0; i < 12 && (stops.Count == 0 || stops[^1] != "row"); i++)
        {
            Press(bed, PhysicalKey.Tab);
            stops.Add(Focused(bed) is ListBoxItem ? "row" : Focused(bed)?.Name ?? Focused(bed)!.GetType().Name);
        }

        // The sortable column headers belong to the list and come before its rows.
        Assert.Equal(["SourceBox", "SortBox", "TickAllBox"], stops[..3]);
        Assert.All(stops[3..^1], stop => Assert.Equal("Button", stop));
        Assert.Equal("row", stops[^1]);
    });

    private static async Task ShowAsync(TagOperationBed bed)
    {
        await bed.ShowAsync();
        await bed.Model.ChangesLoading;
        Dispatcher.UIThread.RunJobs();
    }

    private static Control? Focused(TagOperationBed bed) => bed.Window.FocusManager?.GetFocusedElement() as Control;

    private static void Press(TagOperationBed bed, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        bed.Window.KeyPressQwerty(key, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private static TagOperation Change() =>
        TagOperationBed.Operation(MetadataOperationKind.TagMerge, TagOperationState.Completed, "dog", "puppy") with { ChangedItems = 3 };

    private static TagOperationBed Bed() => new(
        new TagUsage(TagName.From("dog"), null, new TagCounts(10, 10, 0, 0)),
        new TagUsage(TagName.From("puppy"), null, new TagCounts(3, 3, 0, 0)));
}
