using Avalonia.Threading;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Search.Popup;

namespace MediaFileClassifier.Ui.Tests.Search.Popup;

/// <summary>
/// The polite live announcement of the popup's row count (E09-S07-T02, D773): what it says, and at most once per 400 ms.
/// </summary>
public sealed class SearchPopupAnnouncementTests
{
    private readonly ManualClock clock = new();
    private readonly FakeSearchPopupSection section = new(SearchPopupOrder.Tags, "Tags", "a", "b", "c") { Modes = SearchPopupMode.Any };

    [Fact]
    public Task OpeningAndClosing_SaysTheRowCount_ThenNoSuggestions() => TestApp.RunAsync(() =>
    {
        using var host = Host();
        host.SetBoxFocus(true);

        host.Update(new SearchPopupContext("be", 2));
        Assert.Equal("3 suggestions", host.Announcement);

        // Taking the focus announced too; the second one inside the interval waits for it to pass.
        clock.Advance(SearchPopupViewModel.AnnounceInterval);
        Dispatcher.UIThread.RunJobs();
        clock.Advance(SearchPopupViewModel.AnnounceInterval);
        section.Rows.Clear();
        host.Update(new SearchPopupContext("bez", 3));
        Assert.Equal("No suggestions", host.Announcement);
        return Task.CompletedTask;
    });

    [Fact]
    public Task AChangeInsideTheInterval_WaitsForTheRestOfIt() => TestApp.RunAsync(() =>
    {
        using var host = Host();
        host.SetBoxFocus(true);
        host.Update(new SearchPopupContext("be", 2));
        Assert.Equal("3 suggestions", host.Announcement);

        section.Rows.RemoveRange(1, 2);
        clock.Advance(TimeSpan.FromMilliseconds(100));
        host.Update(new SearchPopupContext("bea", 3));
        Assert.Equal("3 suggestions", host.Announcement);

        clock.Advance(TimeSpan.FromMilliseconds(300));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("1 suggestions", host.Announcement);
        return Task.CompletedTask;
    });

    [Fact]
    public Task ClosingOnPurpose_SaysNothing() => TestApp.RunAsync(() =>
    {
        using var host = Host();
        host.SetBoxFocus(true);
        host.Update(new SearchPopupContext("be", 2));
        clock.Advance(SearchPopupViewModel.AnnounceInterval);
        Dispatcher.UIThread.RunJobs();
        clock.Advance(SearchPopupViewModel.AnnounceInterval);

        host.Close();

        Assert.Equal("3 suggestions", host.Announcement);
        return Task.CompletedTask;
    });

    private SearchPopupViewModel Host() => new([section], localizer: TestLocalizer.EnUs(), clock: clock);
}
