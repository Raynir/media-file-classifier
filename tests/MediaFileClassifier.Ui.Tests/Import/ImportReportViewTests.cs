using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Testing.Timing;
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

    private async Task<ImportReportViewModel> ShowAsync()
    {
        var page = await bed.OpenAsync();
        if (page.SelectedTab == (int)ImportReportTab.Review)
        {
            await TestWait.UntilAsync(() => page.Review.Rows.Count > 0, () => "the rows to review");
        }

        window = new Window { Width = 1300, Height = 900, Content = new ImportReportView { DataContext = page } };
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
