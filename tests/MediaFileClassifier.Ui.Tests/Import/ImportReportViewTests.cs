using MediaFileClassifier.Ui.Shortcuts;
using MediaFileClassifier.Ui.Import;
using MediaFileClassifier.Ui.Commands;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Controls;
using MediaFileClassifier.Ui.ViewModels.Import;
using MediaFileClassifier.Ui.Views.Import;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;
using Outcome = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.PackageMatchOutcome;

namespace MediaFileClassifier.Ui.Tests.Import;

/// <summary>The keyboard on the Report page (E07-S09 section 9): tab order, the list as one stop and the row keys.</summary>
public sealed class ImportReportViewTests : IAsyncLifetime
{
    private ImportReportTestBed bed = null!;
    private Window? window;

    public async ValueTask InitializeAsync() => bed = await ImportReportTestBed.CreateAsync();

    public async ValueTask DisposeAsync()
    {
        await TestApp.RunAsync(() => window?.Close());
        await bed.DisposeAsync();
    }

    [Fact]
    public Task Tab_GoesBackUndoTabStripContentThenFooter_AndTheListIsOneStop() => TestApp.RunAsync(async () =>
    {
        bed.HasBackup = true;
        await bed.ReviewReportAsync(3);
        bed.Page.Undo = () => { };
        await ShowAsync();
        Find<Button>("BackButton").Focus(NavigationMethod.Tab);

        // Twice round: the second time, after the list had the focus, must be the same.
        string[] order =
        [
            "UndoButton", "ReviewTab", "FilterBox", "MergeAllButton", "SkipAllButton", "MergeSimilarButton", "row 0", "DetailsButton", "BackButton",
        ];
        Assert.Equal([.. order, .. order], Tabbing(order.Length * 2));
    });

    [Fact]
    public Task Tab_AfterUsingTheListOfAnotherTab_StillGoesToTheTabStrip() => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(3);
        var page = await ShowAsync();
        Find<SplitButton>("MergeSimilarButton").Focus(NavigationMethod.Tab);
        Press(PhysicalKey.Tab);
        page.SelectedTab = (int)ImportReportTab.Unmatched;
        Dispatcher.UIThread.RunJobs();

        Find<Button>("BackButton").Focus(NavigationMethod.Tab);
        Press(PhysicalKey.Tab);

        Assert.Equal("UnmatchedTab", Focused());
    });

    [Theory]
    [InlineData(ImportReportTab.Matched)]
    [InlineData(ImportReportTab.Unmatched)]
    public Task Tab_AfterSwitchingTabs_EntersTheRebuiltListAtItsFirstRow(ImportReportTab other) => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(30);
        var page = await ShowAsync();
        EnterList();
        Press(PhysicalKey.ArrowDown, times: 20);
        Assert.Equal("row 20", Focused());

        page.SelectedTab = (int)other;
        Dispatcher.UIThread.RunJobs();
        page.SelectedTab = (int)ImportReportTab.Review;
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 30);
        Dispatcher.UIThread.RunJobs();
        EnterList();

        Assert.Equal("row 0", Focused());
        Press(PhysicalKey.M);
        Assert.True(((ReviewRowViewModel)page.Review.Rows[0]).IsMerge);
    });

    [Theory]
    [InlineData(PhysicalKey.M, true, false)]
    [InlineData(PhysicalKey.Enter, true, false)]
    [InlineData(PhysicalKey.S, false, true)]
    public Task Review_KeysOnTheFocusedRow_Decide(PhysicalKey key, bool merge, bool skip) => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(3);
        var page = await ShowAsync();
        EnterList();
        Press(PhysicalKey.ArrowDown);
        Press(PhysicalKey.ArrowDown);
        Press(PhysicalKey.ArrowUp);

        Press(key);

        var rows = page.Review.Rows.Cast<ReviewRowViewModel>().ToList();
        Assert.Equal((merge, skip), (rows[1].IsMerge, rows[1].IsSkip));
        Assert.Equal(PackageItemDecision.None, rows[0].Decision);
    });

    [Fact]
    public Task Review_ALetterTypedInThePageNumber_DecidesNothing() => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(250);
        var page = await ShowAsync();
        var box = Find<TextBox>("PageBox");
        Assert.True(box.Focus());
        box.Clear();

        Press(PhysicalKey.M);
        window!.KeyTextInput("m");
        Press(PhysicalKey.S);
        window!.KeyTextInput("s");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("ms", box.Text);
        Assert.All(page.Review.Rows.Cast<ReviewRowViewModel>(), row => Assert.Equal(PackageItemDecision.None, row.Decision));
    });

    [Fact]
    public Task Review_LeftAndRight_MoveBetweenTheRowAndItsButtons_AndSpaceOpens() => TestApp.RunAsync(async () =>
    {
        var (_, targets) = await bed.ReviewReportAsync(1);
        var page = await ShowAsync();
        var row = (ReviewRowViewModel)page.Review.Rows[0];
        EnterList();

        Press(PhysicalKey.Space);
        Assert.Equal([targets[0].Id], bed.LibraryView.Opened);

        Press(PhysicalKey.ArrowRight);
        Assert.Equal("MergeButton", Focused());

        // On a button, S still decides the row; Space stays the button's.
        Press(PhysicalKey.S);
        Assert.True(row.IsSkip);
        Press(PhysicalKey.Space);
        Assert.True(row.IsMerge);
        Assert.Single(bed.LibraryView.Opened);

        Press(PhysicalKey.ArrowRight);
        Press(PhysicalKey.ArrowRight);
        Assert.Equal("OpenButton", Focused());
        Press(PhysicalKey.ArrowRight);
        Assert.Equal("OpenButton", Focused());
        Press(PhysicalKey.ArrowLeft, times: 3);
        Assert.Equal("row 0", Focused());
    });

    [Fact]
    public Task Unmatched_EnterOnASkippedRow_ReviewsItAgain_AndOnAnotherDoesNothing() => TestApp.RunAsync(async () =>
    {
        var missing = ImportReportTestBed.Item(1, Outcome.Unmatched);
        var skipped = ImportReportTestBed.Item(2, Outcome.NeedsReview, PackageMatchKind.LookAlike, 90);
        await bed.ReplaceAsync([missing, skipped]);
        await bed.Library.ImportReport.DecideItemsAsync([skipped.PackageItemId], PackageItemDecision.Skip, ImportReportTestBed.T0, cancellationToken: TestContext.Current.CancellationToken);
        var page = await ShowAsync();
        page.SelectedTab = (int)ImportReportTab.Unmatched;
        await ImportReportTestBed.WaitForRowsAsync(page.Unmatched, 2);
        Dispatcher.UIThread.RunJobs();
        Find<Button>("SaveListButton").Focus(NavigationMethod.Tab);
        Press(PhysicalKey.Tab);

        Press(PhysicalKey.Enter);
        Assert.Empty(bed.Sender.Commands);
        Press(PhysicalKey.ArrowDown);
        Press(PhysicalKey.Enter);

        var command = Assert.IsType<DecidePackageMatchesCommand>(Assert.Single(bed.Sender.Commands));
        Assert.Equal([skipped.PackageItemId], command.PackageItemIds);
    });

    [Fact]
    public Task Action_ThatLeavesTheFocusOnNothing_PutsItOnTheSelectedTab() => TestApp.RunAsync(async () =>
    {
        await bed.ReplaceAsync([ImportReportTestBed.Item(1, Outcome.NeedsReview, PackageMatchKind.NameAndMetadata)]);
        var page = await ShowAsync();
        EnterList();
        var running = new TaskCompletionSource();

        var action = page.RunAsync(() => running.Task);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(window!.FocusManager!.GetFocusedElement());
        running.SetResult();
        await action;
        Dispatcher.UIThread.RunJobs();

        var tab = Assert.IsType<TabItem>(window.FocusManager.GetFocusedElement());
        Assert.Equal("ReviewTab", tab.Name);
    });

    [Theory]
    [InlineData(0, "row 2")]
    [InlineData(1, "MergeButton")]
    [InlineData(3, "OpenButton")]
    public Task Reload_WithTheFocusInARow_KeepsItThere_AndTheNextKeyWorksAtOnce(int right, string expected) => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(4);
        var page = await ShowAsync();
        EnterList();
        Press(PhysicalKey.ArrowDown, times: 2);
        Press(PhysicalKey.ArrowRight, times: right);

        await page.Review.LoadAsync();

        Assert.Equal((expected, 2), (Focused(), ShownList().SelectedIndex));
        Press(PhysicalKey.S);
        Assert.Equal([false, false, true, false], page.Review.Rows.Cast<ReviewRowViewModel>().Select(row => row.IsSkip));
        Press(PhysicalKey.ArrowLeft, times: right);
        Press(PhysicalKey.ArrowUp);
        Assert.Equal("row 1", Focused());
    });

    [Theory]
    [InlineData(1, "row 1")]
    [InlineData(2, "row 1")]
    public Task Reload_ThatDropsTheFocusedRow_MovesTheFocusToItsNeighbour(int row, string expected) => TestApp.RunAsync(async () =>
    {
        var (package, _) = await bed.ReviewReportAsync(3);
        var page = await ShowAsync();
        EnterList();
        Press(PhysicalKey.ArrowDown, times: row);
        var kept = package.Where((_, index) => index != row).Select(item => item.PackageItemId);

        await SkipAsync(package[row].PackageItemId);
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 2);

        Assert.Equal((expected, 1), (Focused(), ShownList().SelectedIndex));
        Assert.Equal(kept, page.Review.Rows.Cast<ReviewRowViewModel>().Select(item => item.PackageItemId));
    });

    [Fact]
    public Task Reload_ThatDropsTheLastRow_MovesTheFocusToTheSelectedTab() => TestApp.RunAsync(async () =>
    {
        var (package, _) = await bed.ReviewReportAsync(1);
        var page = await ShowAsync();
        EnterList();

        await SkipAsync(package[0].PackageItemId);
        await ImportReportTestBed.WaitForRowsAsync(page.Review, 0);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("ReviewTab", Focused());
    });

    [Fact]
    public Task Reload_WithTheFocusOutsideTheList_LeavesIt_AndKeepsTheSelection() => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(4);
        var page = await ShowAsync();
        EnterList();
        Press(PhysicalKey.ArrowDown, times: 2);
        Find<Button>("SkipAllButton").Focus(NavigationMethod.Tab);

        await page.Review.LoadAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(("SkipAllButton", 2), (Focused(), ShownList().SelectedIndex));
    });

    [Fact]
    public Task Reload_AfterScrollingAwayFromTheFocusedRow_KeepsTheScrollPosition() => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(40);
        var page = await ShowAsync();
        EnterList();
        Press(PhysicalKey.ArrowDown);
        var scroll = ShownList().GetVisualDescendants().OfType<ScrollViewer>().First();
        scroll.Offset = new Vector(0, 1500);
        Dispatcher.UIThread.RunJobs();

        await page.Review.LoadAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(("row 1", 1500), (Focused(), scroll.Offset.Y));
    });

    [Fact]
    public Task Reload_OfTheMatchedTab_KeepsTheFocusOnTheRowsButton() => TestApp.RunAsync(async () =>
    {
        var targets = await bed.AddItemsAsync(2);
        var items = targets.Select((_, index) => ImportReportTestBed.Item(index + 1, Outcome.Matched, PackageMatchKind.SameId)).ToList();
        await bed.ReplaceAsync(items, [.. items.Select((item, index) => ImportReportTestBed.Match(item, targets[index]))]);
        var page = await ShowAsync();
        page.Matched.ShowsUnchanged = true;
        page.Matched.IsListShown = true;
        await ImportReportTestBed.WaitForRowsAsync(page.Matched, 2);
        Dispatcher.UIThread.RunJobs();
        Assert.True(ShownList().ContainerFromIndex(1)!.Focus(NavigationMethod.Tab));
        Press(PhysicalKey.ArrowRight);
        Assert.Equal("ShowInLibraryButton", Focused());

        await page.Matched.LoadAsync();

        Assert.Equal("ShowInLibraryButton", Focused());
        Press(PhysicalKey.ArrowLeft);
        Assert.Equal("row 1", Focused());
    });

    [Fact]
    public Task Reload_OfTheConflictsTab_KeepsTheFocusOnTheSameSideOfTheSameCard() => TestApp.RunAsync(async () =>
    {
        var targets = await bed.AddItemsAsync(2);
        var items = targets.Select((_, index) => ImportReportTestBed.Item(index + 1, Outcome.Matched, PackageMatchKind.SameId)).ToList();
        await bed.ReplaceAsync(
            items,
            [.. items.Select((item, index) => ImportReportTestBed.Match(item, targets[index]))],
            [.. items.Select((item, index) => new PackageImportConflict { PackageItemId = item.PackageItemId, ItemId = targets[index].Id, Kind = PackageConflictKind.Favorite, IncomingFlag = true })]);
        var page = await ShowAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Conflicts, 2);
        Dispatcher.UIThread.RunJobs();
        var cards = Find<ItemsControl>("Cards");
        Assert.True(Radios(1)[1].Focus(NavigationMethod.Tab));

        await page.Conflicts.LoadAsync();

        Assert.Same(Radios(1)[1], window!.FocusManager!.GetFocusedElement());

        List<RadioButton> Radios(int card) => [.. cards.ContainerFromIndex(card)!.GetVisualDescendants().OfType<RadioButton>()];
    });

    [Fact]
    public Task Reload_ThatDropsAConflictOfTheFocusedCard_DoesNotMoveTheFocusToAnotherField() => TestApp.RunAsync(async () =>
    {
        var target = (await bed.AddItemsAsync(1))[0];
        var item = ImportReportTestBed.Item(1, Outcome.Matched, PackageMatchKind.SameId);
        await bed.ReplaceAsync(
            [item],
            [ImportReportTestBed.Match(item, target)],
            [
                new PackageImportConflict { PackageItemId = item.PackageItemId, ItemId = target.Id, Kind = PackageConflictKind.Favorite, IncomingFlag = true },
                new PackageImportConflict { PackageItemId = item.PackageItemId, ItemId = target.Id, Kind = PackageConflictKind.ReviewStatus, IncomingFlag = true },
            ]);
        var page = await ShowAsync();
        await ImportReportTestBed.WaitForRowsAsync(page.Conflicts, 1);
        Dispatcher.UIThread.RunJobs();
        var incoming = Radios()[1];
        Assert.True(incoming.Focus(NavigationMethod.Tab));

        var gone = ((ConflictFieldViewModel)incoming.DataContext!).ConflictId;
        await bed.Library.ImportReport.DecideConflictsAsync([gone], PackageConflictDecision.KeepLibrary, ImportReportTestBed.T0, cancellationToken: TestContext.Current.CancellationToken);
        await TestWait.UntilAsync(() => ((ConflictCardViewModel)page.Conflicts.Rows[0]).Fields.Count == 1, () => "the card with one conflict");

        // The card's first control: not the second side of the field that is left.
        Assert.Contains(window!.FocusManager!.GetFocusedElement(), Find<ItemsControl>("Cards").GetVisualDescendants().OfType<Button>());
        Assert.NotSame(Radios()[1], window.FocusManager.GetFocusedElement());

        List<RadioButton> Radios() => [.. Find<ItemsControl>("Cards").GetVisualDescendants().OfType<RadioButton>()];
    });

    [Fact]
    public Task Reload_AfterAnAction_KeepsTheRowTheUserWentToMeanwhile() => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(3);
        var page = await ShowAsync();
        EnterList();
        var hold = bed.HoldCount(filter => filter.Tab == PackageImportTab.NeedsReview);

        // The action is over and the page can be used again, while the rows are still being read.
        var action = page.RunAsync(() => Task.CompletedTask);
        await hold.Reached;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("ReviewTab", Focused());
        EnterList();
        Press(PhysicalKey.ArrowDown);
        var before = page.Review.Rows[1];
        hold.Release();
        await action;

        Assert.NotSame(before, page.Review.Rows[1]);
        Assert.Equal("row 1", Focused());
        Press(PhysicalKey.M);
        Assert.True(((ReviewRowViewModel)page.Review.Rows[1]).IsMerge);
    });

    [Fact]
    public Task AnotherImport_ThatShowsAnotherTab_MovesTheFocusFromTheListToThatTab() => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(3);
        var page = await ShowAsync();
        EnterList();

        await bed.ReplaceAsync([ImportReportTestBed.Item(9, Outcome.Unmatched)]);
        await TestWait.UntilAsync(() => page.SelectedTab == (int)ImportReportTab.Matched, () => "the Matched tab");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("MatchedTab", Focused());
    });

    [Fact]
    public Task Shares_HaveAPatternEach_AndTheLegendRepeatsThem() => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(3);
        await ShowAsync();

        FillPattern[] patterns = [FillPattern.Solid, FillPattern.Stripes, FillPattern.Dots];
        Assert.Equal(patterns, Patterns(Find<Grid>("SharesBar")));
        Assert.Equal(patterns, Patterns(Find<StackPanel>("Legend")));

        static IEnumerable<FillPattern> Patterns(Control parent) => parent.GetVisualDescendants().OfType<PatternFill>().Select(fill => fill.Pattern);
    });

    [Fact]
    public Task Merging_ShowsTheCancelButton_ThatStopsIt() => TestApp.RunAsync(async () =>
    {
        await bed.ReviewReportAsync(3);
        bed.Sender.Merge = async (_, token) =>
        {
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var registration = token.Register(() => cancelled.TrySetResult());
            await cancelled.Task;
            return new PackageResolveResult(PackageResolveOutcome.Stopped);
        };
        var page = await ShowAsync();
        Assert.False(Find<Button>("CancelMergeButton").IsEffectivelyVisible);
        await page.Review.MergeAllCommand.ExecuteAsync(null);

        var applying = page.Review.ApplyCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Find<Button>("CancelMergeButton").IsEffectivelyVisible);
        Find<Button>("CancelMergeButton").Focus(NavigationMethod.Tab);
        Press(PhysicalKey.Space);
        await applying;
        Dispatcher.UIThread.RunJobs();

        Assert.False(Find<Button>("CancelMergeButton").IsEffectivelyVisible);
    });

    private Task SkipAsync(Guid item) =>
        bed.Library.ImportReport.DecideItemsAsync([item], PackageItemDecision.Skip, ImportReportTestBed.T0, cancellationToken: TestContext.Current.CancellationToken);

    private ListBox ShownList() => window!.GetVisualDescendants().OfType<ListBox>().Single(list => list is { Name: "List", IsEffectivelyVisible: true });

    private async Task<ImportReportViewModel> ShowAsync()
    {
        var page = await bed.OpenAsync();
        if (page.SelectedTab == (int)ImportReportTab.Review)
        {
            await TestWait.UntilAsync(() => page.Review.Rows.Count > 0, () => "the rows to review");
        }

        window = new Window { Width = 1300, Height = 900, Content = new ImportReportView { DataContext = page } };
        var registry = new CommandRegistry(
            [new ReportCommands(new Lazy<ImportReportViewModel>(page))], TestLocalizer.EnUs(), new Commands.FakeCapabilityGate());
        new ShortcutHandler(new Keymap(registry), new ShortcutReferenceState()).Attach(window);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return page;
    }

    private void EnterList()
    {
        Find<SplitButton>("MergeSimilarButton").Focus(NavigationMethod.Tab);
        Press(PhysicalKey.Tab);
    }

    private List<string> Tabbing(int times)
    {
        var order = new List<string>();
        for (var i = 0; i < times; i++)
        {
            Press(PhysicalKey.Tab);
            order.Add(Focused());
        }

        return order;
    }

    private T Find<T>(string name)
        where T : Control => window!.GetVisualDescendants().OfType<T>().First(control => control.Name == name);

    private void Press(PhysicalKey key, int times = 1)
    {
        for (var i = 0; i < times; i++)
        {
            window!.KeyPressQwerty(key, RawInputModifiers.None);
            window!.KeyReleaseQwerty(key, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }
    }

    // A list row by its place in the list, anything else by its name.
    private string Focused()
    {
        var focused = (Control)window!.FocusManager!.GetFocusedElement()!;
        return focused is ListBoxItem item ? $"row {item.FindAncestorOfType<ListBox>()!.IndexFromContainer(item)}" : focused.Name ?? focused.GetType().Name;
    }
}
