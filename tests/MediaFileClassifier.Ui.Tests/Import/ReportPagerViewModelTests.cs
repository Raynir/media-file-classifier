using MediaFileClassifier.Ui.ViewModels.Import;

namespace MediaFileClassifier.Ui.Tests.Import;

/// <summary>The pages of a list of the Report page: 50 rows each, Previous, Next and the page box.</summary>
public sealed class ReportPagerViewModelTests
{
    private int loads;

    [Theory]
    [InlineData(0, 1, false)]
    [InlineData(1, 1, false)]
    [InlineData(50, 1, false)]
    [InlineData(51, 2, true)]
    [InlineData(101, 3, true)]
    public void SetCount_CountsPagesOfFiftyRows(int count, int pages, bool hasPages)
    {
        var pager = Pager();

        pager.SetCount(count);

        Assert.Equal((pages, hasPages, $"of {pages}"), (pager.PageCount, pager.HasPages, pager.OfText));
    }

    [Fact]
    public async Task NextAndPrevious_MoveOnePageAndLoad_AndStopAtTheEnds()
    {
        var pager = Pager();
        pager.SetCount(120);
        Assert.False(pager.PreviousCommand.CanExecute(null));

        await pager.NextCommand.ExecuteAsync(null);
        await pager.NextCommand.ExecuteAsync(null);

        Assert.Equal((3, 100, "3", 2), (pager.Page, pager.Offset, pager.PageInput, loads));
        Assert.False(pager.NextCommand.CanExecute(null));

        await pager.PreviousCommand.ExecuteAsync(null);

        Assert.Equal((2, 50, 3), (pager.Page, pager.Offset, loads));
    }

    [Theory]
    [InlineData("2", 2, 1)]
    [InlineData("99", 3, 1)]
    [InlineData("-4", 1, 0)]
    [InlineData("0", 1, 0)]
    [InlineData("two", 1, 0)]
    [InlineData("", 1, 0)]
    public async Task GoTo_TakesThePageBox_WithinThePages(string typed, int page, int expectedLoads)
    {
        var pager = Pager();
        pager.SetCount(120);
        pager.PageInput = typed;

        await pager.GoToCommand.ExecuteAsync(null);

        Assert.Equal((page, expectedLoads), (pager.Page, loads));
        Assert.Equal(page.ToString(System.Globalization.CultureInfo.CurrentCulture), pager.PageInput);
    }

    [Fact]
    public async Task SetCount_WithFewerRows_KeepsThePageWithinThem_AndResetGoesBackWithoutLoading()
    {
        var pager = Pager();
        pager.SetCount(120);
        pager.PageInput = "3";
        await pager.GoToCommand.ExecuteAsync(null);

        pager.SetCount(60);
        Assert.Equal(2, pager.Page);

        pager.Reset();

        Assert.Equal((1, "1", 1), (pager.Page, pager.PageInput, loads));
    }

    private ReportPagerViewModel Pager() => new(TestLocalizer.EnUs(), () =>
    {
        loads++;
        return Task.CompletedTask;
    });
}
