using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Playback;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.Ui.ViewModels.Viewer;
using MediaFileClassifier.Ui.Views.Viewer;
using MediaFileClassifier.UseCases.Browsing.ItemLocation;

namespace MediaFileClassifier.Ui.Tests.Viewer;

public sealed partial class ViewerViewModelTests
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan AlmostInterval = Interval - TimeSpan.FromMilliseconds(1);

    [Fact]
    public Task Slideshow_Pictures_StayForTheInterval_AndStartOverAtTheEnd() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await StartSlideshowAsync(bed);

        Assert.True(bed.Viewer.IsSlideshow);
        Assert.False(bed.Viewer.ControlsVisible);
        Assert.Equal(1, bed.Screen.Held);
        foreach (var next in new[] { "1", "2", "0" })
        {
            Elapse(bed, AlmostInterval);
            Assert.NotEqual(next, bed.Shown);
            await MovedOnAsync(bed, TimeSpan.FromMilliseconds(1), next);
        }

        Assert.Equal(1, bed.Screen.Held);
    });

    [Fact]
    public Task Slideshow_AnotherInterval_StartsTheTimeOver_AndIsRemembered() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await StartSlideshowAsync(bed);
        Elapse(bed, AlmostInterval);

        bed.Viewer.SetInterval(10);
        bed.Viewer.SetInterval(7);
        await TimingAsync(bed);

        Assert.Equal(10, bed.Viewer.IntervalSeconds);
        Assert.Equal(10, bed.Settings.Current.ViewerSlideshowSeconds);
        Elapse(bed, TimeSpan.FromSeconds(10) - TimeSpan.FromMilliseconds(1));
        Assert.Equal("0", bed.Shown);
        await MovedOnAsync(bed, TimeSpan.FromMilliseconds(1), "1");
    });

    [Fact]
    public Task Slideshow_Paused_StaysAndLetsTheScreenTurnOff_AndGoesOnWithSpace() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await StartSlideshowAsync(bed);

        bed.Viewer.TogglePlay();

        Assert.True(bed.Viewer.IsSlideshowPaused);
        Assert.Equal(0, bed.Screen.Held);
        Elapse(bed, Interval * 3);
        Assert.Equal("0", bed.Shown);

        bed.Viewer.TogglePlay();
        Assert.Equal(1, bed.Screen.Held);
        await TimingAsync(bed);
        await MovedOnAsync(bed, Interval, "1");
    });

    [Fact]
    public Task Slideshow_MovedByHand_GoesRound_AndTheTimeStartsOver() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await StartSlideshowAsync(bed);
        Elapse(bed, AlmostInterval);

        await bed.Viewer.PreviousAsync();
        await LoadedAsync(bed);

        Assert.Equal("2", bed.Shown);
        Assert.Null(bed.Viewer.Notice);
        Elapse(bed, AlmostInterval);
        Assert.Equal("2", bed.Shown);
        await MovedOnAsync(bed, TimeSpan.FromMilliseconds(1), "0");
    });

    [Fact]
    public Task Escape_StopsTheSlideshow_ThenLeaves() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await StartSlideshowAsync(bed);

        bed.Viewer.Escape();

        Assert.True(bed.Viewer.IsOpen);
        Assert.False(bed.Viewer.IsSlideshow);
        Assert.True(bed.Viewer.ControlsVisible);
        Assert.Equal(0, bed.Screen.Held);
        Elapse(bed, Interval * 2);
        Assert.Equal("0", bed.Shown);

        bed.Viewer.Escape();
        Assert.False(bed.Viewer.IsOpen);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Slideshow_ViewerClosedOrDisposed_LetsTheScreenTurnOff(bool dispose) => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await StartSlideshowAsync(bed);

        if (dispose)
        {
            bed.Viewer.Dispose();
        }
        else
        {
            bed.Viewer.Close();
            Assert.False(bed.Viewer.IsSlideshow);
        }

        Assert.Equal(0, bed.Screen.Held);
    });

    [Fact]
    public Task Slideshow_TheScreenCantBeKeptOn_StillRuns() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        bed.Screen.Fails = true;

        await StartSlideshowAsync(bed);

        await MovedOnAsync(bed, Interval, "1");
    });

    [Fact]
    public Task Slideshow_OneResult_DoesntStart() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this, count: 1);
        await bed.ShowAsync();
        await bed.Viewer.Sequencing;

        await bed.Viewer.StartSlideshowAsync();

        Assert.False(bed.Viewer.IsSlideshow);
        Assert.Equal(0, bed.Screen.Held);
    });

    [Fact]
    public Task Slideshow_NothingCanBeShown_StopsAfterOneRound_AndSaysSo() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this) { Availability = ItemAvailability.Offline };
        await StartSlideshowAsync(bed);

        await MovedOnAsync(bed, Interval, "1");
        await MovedOnAsync(bed, Interval, "2");
        Elapse(bed, Interval);
        await TestWait.UntilAsync(() => !bed.Viewer.IsSlideshow, () => "the slideshow to stop");

        Assert.Equal("Nothing in this slideshow can be shown.", bed.Viewer.Notice);
        Assert.Equal(0, bed.Screen.Held);
    });

    [Fact]
    public Task Slideshow_AVideo_PlaysToItsEnd() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this) { File = "video.mp4", Type = MediaType.Video };
        var player = await StartVideoSlideshowAsync(bed);

        player.SetState(PlaybackState.Playing, TimeSpan.FromMinutes(1));
        await TestWait.UntilAsync(() => bed.Viewer.Video!.IsPlaying, () => "the video to play");
        Elapse(bed, Interval * 3);
        Assert.Equal("0", bed.Shown);

        player.SetState(PlaybackState.Ended);
        await TestWait.UntilAsync(() => bed.Shown == "1", () => "the next item");
    });

    [Fact]
    public Task Slideshow_TheVideoIsPausedOnItsOwn_PausesTheSlideshow() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this) { File = "video.mp4", Type = MediaType.Video };
        var player = await StartVideoSlideshowAsync(bed);
        player.SetState(PlaybackState.Playing);
        await TestWait.UntilAsync(() => bed.Viewer.Video!.IsPlaying, () => "the video to play");

        player.SetState(PlaybackState.Paused);

        await TestWait.UntilAsync(() => bed.Viewer.IsSlideshowPaused, () => "the slideshow to pause");
        Assert.Equal(0, bed.Screen.Held);
    });

    [Fact]
    public Task Slideshow_AVideoThatFails_StaysForTheInterval() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this) { File = "video.mp4", Type = MediaType.Video };
        var player = await StartVideoSlideshowAsync(bed);

        player.SetState(PlaybackState.Failed, error: "No video frame");
        await TestWait.UntilAsync(() => bed.Viewer.IsTiming, () => "the failed video's time to start");

        await MovedOnAsync(bed, Interval, "1");
    });

    [Fact]
    public Task AVideo_WithoutASlideshow_KeepsTheScreenOnOnlyWhileItPlays() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this) { File = "video.mp4", Type = MediaType.Video };
        await bed.ShowAsync();
        var player = await OpenedPlayerAsync(bed);
        Assert.Equal(0, bed.Screen.Held);

        player.SetState(PlaybackState.Playing);
        await TestWait.UntilAsync(() => bed.Screen.Held == 1, () => "the screen to be kept on");
        player.SetState(PlaybackState.Paused);
        await TestWait.UntilAsync(() => bed.Screen.Held == 0, () => "the screen to be let go");
    });

    [Fact]
    public Task SlideshowView_SwapsTheBars_PausesOnZoom_AndOffersTheIntervals() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await bed.ShowAsync();
        using var view = new ViewerView { DataContext = bed.Viewer };
        var window = new Window { Content = view, Width = 1000, Height = 700 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var top = view.FindControl<Border>("TopBar")!;
        var bar = view.FindControl<Border>("SlideshowBar")!;

        await bed.Viewer.StartSlideshowAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.False(top.IsVisible);
        Assert.False(bar.IsVisible);

        bed.Viewer.ShowControls();
        Dispatcher.UIThread.RunJobs();
        Assert.False(top.IsVisible);
        Assert.True(bar.IsVisible);

        var button = view.FindControl<Button>("IntervalButton")!;
        var intervals = (MenuFlyout)button.Flyout!;
        button.Focus(NavigationMethod.Tab);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.True(intervals.IsOpen);
        var items = intervals.ItemsSource!.Cast<MenuItem>().ToList();
        Assert.Equal(["Every 3 s", "Every 5 s", "Every 10 s", "Every 20 s", "Every 30 s"], items.Select(item => (string)item.Header!));
        Assert.True(items[1].IsChecked);
        items[2].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(10, bed.Viewer.IntervalSeconds);
        intervals.Hide();

        bed.Viewer.Zoom(ViewerZoom.In);
        Dispatcher.UIThread.RunJobs();
        Assert.True(bed.Viewer.IsSlideshowPaused);

        bed.Viewer.StopSlideshow();
        Dispatcher.UIThread.RunJobs();
        Assert.True(top.IsVisible);
        Assert.False(bar.IsVisible);
        window.Close();
    });

    [Fact]
    public Task Neighbours_AreLoadedAhead_AndShownWithoutTheDelay() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await bed.ShowAsync();
        await bed.Viewer.Sequencing;
        await bed.Viewer.Ahead.Loading;
        Assert.Equivalent(new[] { bed.Source.Ids[1], bed.Source.Ids[2] }, bed.Viewer.Ahead.Ids, strict: true);

        await bed.Viewer.NextAsync();
        await bed.Viewer.Loading;

        Assert.Equal("1", bed.Shown);
        Assert.Equal(new Size(400, 300), bed.Viewer.PreviewImageSize);
        Assert.Equivalent(new[] { bed.Source.Ids[0], bed.Source.Ids[2] }, bed.Viewer.Ahead.Ids, strict: true);
    });

    [Fact]
    public Task Neighbours_OnlyTheNextTwoAndThePreviousOneAreHeld_AndNothingAfterClosing() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this, count: 10);
        await bed.ShowAsync();
        await bed.Viewer.Sequencing;

        await bed.Viewer.LastAsync();
        await LoadedAsync(bed);
        await bed.Viewer.PreviousAsync();
        await LoadedAsync(bed);

        var ids = bed.Source.Ids;
        Assert.Equivalent(new[] { ids[7], ids[9] }, bed.Viewer.Ahead.Ids, strict: true);

        bed.Viewer.Close();
        Assert.Empty(bed.Viewer.Ahead.Ids);
    });

    [Fact]
    public Task Neighbours_Videos_GetNoPlayerOfTheirOwn() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this) { File = "video.mp4", Type = MediaType.Video };
        await bed.ShowAsync();
        await bed.Viewer.Sequencing;
        await OpenedPlayerAsync(bed);

        await bed.Viewer.Ahead.Loading;

        Assert.Single(bed.ViewerPlayers.Players);
    });

    [Fact]
    public Task Slideshow_Paused_AnAnimationArrivesPaused() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this) { File = "gif-variable-delays.gif", Type = MediaType.AnimatedImage };
        await StartSlideshowAsync(bed);
        bed.Viewer.ToggleSlideshowPause();

        await bed.Viewer.NextAsync();
        await LoadedAsync(bed);

        Assert.False(bed.Viewer.Animation!.IsPlaying);
    });

    [Fact]
    public Task Slideshow_OnAnEndedVideo_PlaysItAgain() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this) { File = "video.mp4", Type = MediaType.Video };
        await bed.ShowAsync();
        var player = await OpenedPlayerAsync(bed);
        player.SetState(PlaybackState.Ended, TimeSpan.FromMinutes(1));
        await TestWait.UntilAsync(() => bed.Viewer.Video!.State == PlaybackState.Ended, () => "the video to end");
        await bed.Viewer.Sequencing;

        await bed.Viewer.StartSlideshowAsync();

        await TestWait.UntilAsync(() => player.Requests.Contains("Play"), () => "the video to be played again");
        Assert.Equal("0", bed.Shown);
    });

    [Fact]
    public Task Slideshow_TheOtherResultsRemoved_Stops() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await StartSlideshowAsync(bed);
        bed.Removed.Add(bed.Source.Ids[1]);
        bed.Removed.Add(bed.Source.Ids[2]);

        Elapse(bed, Interval);
        await TimingAsync(bed);
        Elapse(bed, Interval);

        await TestWait.UntilAsync(() => !bed.Viewer.IsSlideshow, () => "the slideshow to stop");
        Assert.Equal("0", bed.Shown);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Slideshow_WindowMinimizedOrInTheTray_PausesAndStaysPaused(bool tray) => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await StartSlideshowAsync(bed);
        using var view = new ViewerView { DataContext = bed.Viewer };
        var window = new Window { Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        if (tray)
        {
            window.Hide();
        }
        else
        {
            window.WindowState = WindowState.Minimized;
        }

        Assert.True(bed.Viewer.IsSlideshowPaused);
        Assert.Equal(0, bed.Screen.Held);
        Elapse(bed, Interval * 3);
        Assert.Equal("0", bed.Shown);

        window.Show();
        window.WindowState = WindowState.Normal;
        Dispatcher.UIThread.RunJobs();

        Assert.True(bed.Viewer.IsSlideshowPaused);
        Assert.Equal(0, bed.Screen.Held);
        window.Close();
    });

    [Fact]
    public Task Slideshow_StartedWhileTheWindowIsMinimized_StartsPaused() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await bed.ShowAsync();
        await LoadedAsync(bed);
        using var view = new ViewerView { DataContext = bed.Viewer };
        var window = new Window { Content = view };
        window.Show();
        window.WindowState = WindowState.Minimized;
        Dispatcher.UIThread.RunJobs();

        await bed.Viewer.StartSlideshowAsync();

        Assert.True(bed.Viewer.IsSlideshowPaused);
        Assert.Equal(0, bed.Screen.Held);
        window.Close();
    });

    [Theory]
    [InlineData(5, 0, 5)]
    [InlineData(5, 2, 5)]
    [InlineData(5, 12, 12)]
    [InlineData(5, 45, 30)]
    public void StayTime_AnAnimationPlaysOneLoop_UpToThirtySeconds(int interval, int loop, int expected) =>
        Assert.Equal(TimeSpan.FromSeconds(expected), ViewerViewModel.StayTime(TimeSpan.FromSeconds(interval), TimeSpan.FromSeconds(loop)));

    private static async Task LoadedAsync(Bed bed)
    {
        var loading = bed.Viewer.Loading;
        await TestWait.UntilAsync(
            () =>
            {
                if (!loading.IsCompleted)
                {
                    bed.Clock.Advance(DetailsPanelViewModel.OriginalDelay);
                }

                return loading.IsCompleted;
            },
            () => "the item to load");

        await TimingAsync(bed);
    }

    // The slideshow starts the item's time a few continuations after it's shown.
    private static Task TimingAsync(Bed bed) => TestWait.UntilAsync(
        () => !bed.Viewer.IsSlideshow || bed.Viewer.IsSlideshowPaused || bed.Viewer.Video is { IsPlaying: true } || bed.Viewer.IsTiming
            || (bed.Viewer.Item?.MediaType == MediaType.Video && !bed.Viewer.HasProblem),
        () => "the item's time to start");

    private static void Elapse(Bed bed, TimeSpan time)
    {
        bed.Clock.Advance(time);
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task MovedOnAsync(Bed bed, TimeSpan time, string next)
    {
        Elapse(bed, time);
        await TestWait.UntilAsync(() => bed.Shown == next, () => $"item {next}, shown {bed.Shown}");
        await LoadedAsync(bed);
    }

    private static async Task StartSlideshowAsync(Bed bed)
    {
        await bed.ShowAsync();
        await bed.Viewer.StartSlideshowAsync();
        await TimingAsync(bed);
    }

    private static async Task<Testing.Media.FakePreviewPlayer> OpenedPlayerAsync(Bed bed)
    {
        await TestWait.UntilAsync(
            () =>
            {
                bed.Clock.Advance(TimeSpan.FromMilliseconds(50));
                return bed.ViewerPlayers.Players.Count > 0 && bed.ViewerPlayers.Player.Requests.Count > 0;
            },
            () => "the video to open");
        return bed.ViewerPlayers.Player;
    }

    // Opens the video, starts the slideshow and waits until it asked the video to play.
    private static async Task<Testing.Media.FakePreviewPlayer> StartVideoSlideshowAsync(Bed bed)
    {
        await StartSlideshowAsync(bed);
        var player = await OpenedPlayerAsync(bed);
        player.SetState(PlaybackState.Paused, TimeSpan.FromMinutes(1));
        await TestWait.UntilAsync(() => player.Requests.Contains("Play"), () => "the video to be played");
        return player;
    }

    private sealed class ScreenPlatform : IPlatformServices
    {
        public int Held { get; private set; }

        public bool Fails { get; set; }

        public IAppPaths Paths => throw new NotSupportedException();

        public bool CanRevealInFileExplorer => false;

        public IDisposable KeepScreenOn()
        {
            if (Fails)
            {
                throw new InvalidOperationException("No screen.");
            }

            Held++;
            return new Hold(this);
        }

        public Task<FolderHandle?> PickFolderAsync(string title, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<FileLocation>> PickFilesAsync(FilePickerRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task RevealInFileExplorerAsync(FileLocation location, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task OpenWithDefaultAppAsync(FileLocation location, CancellationToken cancellationToken = default) => Task.CompletedTask;

        private sealed class Hold(ScreenPlatform owner) : IDisposable
        {
            public void Dispose() => owner.Held--;
        }
    }
}
