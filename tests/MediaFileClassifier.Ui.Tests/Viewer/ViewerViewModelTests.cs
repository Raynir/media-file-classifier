using Avalonia;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Playback;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Ui.Playback;
using MediaFileClassifier.Ui.Tests.Playback;
using MediaFileClassifier.Infrastructure.Media.Images;
using MediaFileClassifier.Infrastructure.Media.Thumbnails;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Media;
using MediaFileClassifier.Testing.Platform;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Tests.Shell;
using MediaFileClassifier.Ui.ViewModels.Details;
using MediaFileClassifier.Ui.ViewModels.Viewer;
using MediaFileClassifier.UseCases.Browsing.ItemDetails;
using MediaFileClassifier.UseCases.Browsing.ItemLocation;
using MediaFileClassifier.UseCases.Collections.GetItemCollections;
using MediaFileClassifier.UseCases.Favorites.GetFavoriteState;
using MediaFileClassifier.UseCases.Favorites.ToggleFavorite;
using MediatR;
using SkiaSharp;

namespace MediaFileClassifier.Ui.Tests.Viewer;

public sealed partial class ViewerViewModelTests : IDisposable
{
    private readonly TemporaryFolder temp = new();

    public void Dispose() => temp.Dispose();

    [Fact]
    public Task OpenAsync_AnImage_ShowsItFullScreen_WithTheThumbnailFirstAndThenTheOriginal() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);

        Assert.True(await bed.Viewer.OpenAsync(bed.Source.Ids[0]));

        Assert.Same(bed.Viewer, bed.Regions.Viewer);
        Assert.True(bed.Regions.IsViewerFullScreen);
        await TestWait.UntilAsync(() => bed.Viewer.PreviewBitmap is not null, () => "the thumbnail to show");
        var thumbnail = bed.Viewer.PreviewBitmap;
        Assert.False(bed.Viewer.Loading.IsCompleted);
        bed.Clock.Advance(DetailsPanelViewModel.OriginalDelay);
        await bed.Viewer.Loading;
        Assert.NotSame(thumbnail, bed.Viewer.PreviewBitmap);
        Assert.Equal("IMG_0.png", bed.Viewer.PictureName);
    });

    [Fact]
    public Task OpenAsync_AnAnimatedImage_PlaysIt() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this) { File = "gif-variable-delays.gif", Type = MediaType.AnimatedImage };

        await bed.ShowAsync();

        var animation = bed.Viewer.Animation;
        Assert.NotNull(animation);
        Assert.True(animation.IsPlaying);
        bed.Viewer.TogglePlay();
        Assert.False(animation.IsPlaying);
        bed.Viewer.StepFrame(forward: true);
        Assert.Equal(1, animation.FrameIndex);
        bed.Viewer.StepFrame(forward: false);
        Assert.Equal(0, animation.FrameIndex);

        bed.Viewer.Close();
        Assert.Null(bed.Viewer.Animation);
        Assert.Null(animation.PlaybackSource);
    });

    [Fact]
    public Task OpenAsync_AVideo_OpensItPaused_WithItsOwnPlayerAndThePanelsVolume() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this) { File = "video.mp4", Type = MediaType.Video };
        bed.PanelVideo.Volume = 40;
        bed.PanelVideo.IsMuted = true;

        await bed.ShowAsync();

        await TestWait.UntilAsync(() => bed.ViewerPlayers.Players.Count == 1, () => "the viewer to load");
        var player = bed.ViewerPlayers.Players[0];
        Assert.Contains(player.Requests, request => request.StartsWith("Open", StringComparison.Ordinal));
        Assert.DoesNotContain("Play", player.Requests);
        Assert.Equal(40, player.Volume);
        Assert.True(player.IsMuted);
        bed.Viewer.ToggleMute();
        bed.Viewer.Close();
        Assert.True(player.IsDisposed);
        Assert.False(bed.PanelVideo.IsMuted);
    });

    [Fact]
    public Task OpenAsync_WhileThePanelPlaysTheVideo_ReleasesIt_AndCloseBringsItBack() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this) { File = "video.mp4", Type = MediaType.Video };
        await bed.Panel.OpenAsync(bed.Source.Ids[0]);
        bed.Select(0);
        await TestWait.UntilAsync(() => bed.Panel.Item is not null, () => "the viewer to load");
        bed.Clock.Advance(DetailsPanelViewModel.OriginalDelay);
        await TestWait.UntilAsync(() => bed.PanelPlayers.Players.Count == 1, () => "the viewer to load");

        await bed.ShowAsync();

        Assert.True(bed.PanelPlayers.Players[0].IsDisposed);
        Assert.False(bed.PanelVideo.IsActive);

        bed.Viewer.Close();

        Assert.Null(bed.Regions.Viewer);
        Assert.False(bed.Regions.IsViewerFullScreen);
        Assert.True(bed.PanelVideo.IsActive);
        Assert.Equal(1, bed.BrowserFocused);
    });

    [Fact]
    public Task OpenAsync_WhenTheSelectionLoadsWhileTheViewerIsOpen_ThePanelStartsNoPlayer() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this) { File = "video.mp4", Type = MediaType.Video };
        await bed.ShowAsync();

        bed.Select(1);
        await bed.Panel.Loading;
        bed.Clock.Advance(DetailsPanelViewModel.OriginalDelay);

        Assert.False(bed.PanelVideo.IsActive);
        Assert.Empty(bed.PanelPlayers.Players);
    });

    [Fact]
    public Task OpenAsync_WhileAlreadyOpen_KeepsTheShownItem() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await bed.ShowAsync();

        Assert.False(await bed.Viewer.OpenAsync(bed.Source.Ids[1]));

        Assert.Equal(bed.Source.Ids[0], bed.Viewer.Item?.Id);
    });

    [Fact]
    public Task OpenAsync_WhenTheItemIsGone_DoesNotOpen() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this) { Gone = true };

        Assert.False(await bed.Viewer.OpenAsync(bed.Source.Ids[0]));

        Assert.Null(bed.Regions.Viewer);
    });

    [Fact]
    public Task ToggleFullScreen_IsRememberedForTheNextOpen() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await bed.ShowAsync();

        bed.Viewer.ToggleFullScreen();
        bed.Viewer.Close();
        await bed.ShowAsync();

        Assert.True(bed.Settings.Current.ViewerInWindow);
        Assert.False(bed.Regions.IsViewerFullScreen);
    });

    [Fact]
    public Task AnotherBrowserPage_ClosesTheViewer() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await bed.ShowAsync();

        bed.Regions.Browser = bed.Panel;

        Assert.Null(bed.Regions.Viewer);
    });

    [Fact]
    public Task Eject_LetsTheVideoGo_AndACancelledOneOpensItAgain() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this) { File = "video.mp4", Type = MediaType.Video };
        await bed.ShowAsync();
        await TestWait.UntilAsync(() => bed.ViewerPlayers.Players.Count == 1, () => "the viewer to load");
        var registration = bed.Ejects.Registrations[^1];

        registration.RequestEject();
        Assert.True(bed.ViewerPlayers.Players[0].IsDisposed);

        registration.CancelEject();
        bed.Clock.Advance(DetailsPanelViewModel.OriginalDelay);
        await TestWait.UntilAsync(() => bed.ViewerPlayers.Players.Count == 2, () => "the viewer to load");
    });

    [Theory]
    [InlineData(2560, 1440, 1920, 1080)]
    [InlineData(1366, 768, 1366, 768)]
    [InlineData(2160, 3840, 1080, 1920)]
    public void VideoLimit_IsTheScreenUpTo1080p(int width, int height, int expectedWidth, int expectedHeight) =>
        Assert.Equal(new PixelSize(expectedWidth, expectedHeight), ViewerViewModel.VideoLimit(new PixelSize(width, height)));

    [Fact]
    public Task NextAndPrevious_FollowTheResultOrder_WithACounter() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await bed.OpenAsync(0);

        await bed.Viewer.NextAsync();
        Assert.Equal(("1", "2 of 3"), (bed.Shown, bed.Viewer.CounterText));
        Assert.Equal("IMG_1.png, 2 of 3", bed.Viewer.Announcement);

        await bed.Viewer.LastAsync();
        await bed.Viewer.PreviousAsync();
        Assert.Equal(("1", "2 of 3"), (bed.Shown, bed.Viewer.CounterText));

        await bed.Viewer.FirstAsync();
        Assert.Equal(("0", "1 of 3"), (bed.Shown, bed.Viewer.CounterText));
    });

    [Fact]
    public Task Arrows_AtTheEnds_StayWithAShortNotice() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await bed.OpenAsync(0);

        await bed.Viewer.PreviousAsync();
        Assert.Equal(("0", "First item"), (bed.Shown, bed.Viewer.Notice));

        bed.Clock.Advance(ViewerViewModel.NoticeTime);
        await TestWait.UntilAsync(() => bed.Viewer.Notice is null, () => "the notice to go");

        await bed.Viewer.LastAsync();
        await bed.Viewer.NextAsync();
        Assert.Equal(("2", "Last item"), (bed.Shown, bed.Viewer.Notice));
    });

    [Fact]
    public Task Next_AfterTheResultsChanged_KeepsTheOrderFromOpening() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await bed.OpenAsync(0);
        var second = bed.Source.Ids[1];

        bed.Source.Resize(5);
        await bed.Viewer.NextAsync();

        Assert.Equal(second, bed.Viewer.Item!.Id);
        Assert.Equal("2 of 3", bed.Viewer.CounterText);
    });

    [Theory]
    [InlineData(2, "2 of 2 selected")]
    [InlineData(1, "1 of 2 selected")]
    public Task OpenAsync_WithSeveralSelected_GoesThroughOnlyThose(int opened, string counter) => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await bed.Selection.ApplyAsync(0, SelectionGesture.Replace);
        await bed.Selection.ApplyAsync(2, SelectionGesture.Toggle);

        // Opening the second, which isn't selected, starts at the first selected one.
        await bed.OpenAsync(opened);

        Assert.Equal(counter, bed.Viewer.CounterText);
        Assert.Equal(opened == 2 ? "2" : "0", bed.Shown);
    });

    [Fact]
    public Task Next_OverARemovedItem_ShowsTheOneAfterIt_AndClosesWhenNoneIsLeft() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await bed.OpenAsync(0);
        bed.Removed.Add(bed.Source.Ids[1]);

        await bed.Viewer.NextAsync();
        Assert.Equal(("2", "2 of 2"), (bed.Shown, bed.Viewer.CounterText));

        bed.Removed.UnionWith(bed.Source.Ids);
        await bed.Viewer.PreviousAsync();
        Assert.False(bed.Viewer.IsOpen);
    });

    [Fact]
    public Task Previous_OverARemovedItem_ShowsTheOneBeforeIt() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await bed.OpenAsync(0);
        await bed.Viewer.LastAsync();
        bed.Removed.Add(bed.Source.Ids[1]);

        await bed.Viewer.PreviousAsync();

        Assert.Equal(("0", "1 of 2"), (bed.Shown, bed.Viewer.CounterText));
    });

    [Fact]
    public Task Next_PressedAgainBeforeTheItemIsRead_ShowsOnlyTheLastOne() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await bed.OpenAsync(0);
        var gate = new TaskCompletionSource();
        bed.DetailsGate = gate.Task;

        var first = bed.Viewer.NextAsync();
        var second = bed.Viewer.NextAsync();
        Assert.Equal("3 of 3", bed.Viewer.CounterText);
        gate.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal("2", bed.Shown);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Close_AfterMoving_FocusesTheLastItemInTheBrowser(bool picked) => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        if (picked)
        {
            await bed.Selection.SelectAllAsync();
        }

        await bed.OpenAsync(0);
        await bed.Viewer.NextAsync();
        bed.Viewer.Close();
        await bed.Viewer.Returning;

        Assert.Equal((bed.Source.Ids[1], picked), Assert.Single(bed.Revealed));
        Assert.Equal(1, bed.BrowserFocused);
    });

    [Fact]
    public Task Close_WithoutMoving_LeavesTheBrowserAsItWas() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await bed.OpenAsync(0);

        bed.Viewer.Close();

        Assert.Empty(bed.Revealed);
        Assert.Equal(1, bed.BrowserFocused);
    });

    [Fact]
    public Task Controls_HideAfterAWhile_UnlessHeld() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await bed.OpenAsync(0);
        bed.Viewer.HoldControls = true;
        bed.Clock.Advance(ViewerViewModel.ControlsTime);
        Assert.True(bed.Viewer.ControlsVisible);

        bed.Viewer.HoldControls = false;
        await TestWait.UntilAsync(
            () =>
            {
                bed.Clock.Advance(ViewerViewModel.ControlsTime);
                return !bed.Viewer.ControlsVisible;
            },
            () => "the controls to hide");

        bed.Viewer.ShowControls();
        Assert.True(bed.Viewer.ControlsVisible);
    });

    [Fact]
    public Task MetadataAndFavorite_FollowTheItem_AndThePanelIsRemembered() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await bed.OpenAsync(0);
        Assert.False(bed.Viewer.IsMetadataOpen);

        bed.Viewer.ToggleMetadata();
        await bed.Viewer.ToggleFavoriteAsync();
        Assert.True(bed.Settings.Current.ViewerMetadata);
        Assert.True(bed.Viewer.IsFavorite);
        Assert.Contains(bed.Viewer.MetadataRows, row => row.Value.Contains("PNG", StringComparison.Ordinal));

        await bed.Viewer.NextAsync();
        Assert.True(bed.Viewer.IsMetadataOpen);
        Assert.False(bed.Viewer.IsFavorite);
    });

    [Theory]
    [InlineData(ItemAvailability.Offline, "The folder is offline.")]
    [InlineData(ItemAvailability.Missing, "The file is missing.")]
    public Task OpenAsync_AFileThatIsNotThere_SaysSo(ItemAvailability availability, string problem) => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this) { Availability = availability };

        await bed.OpenAsync(0);

        Assert.Equal(problem, bed.Viewer.Problem);
        Assert.False(bed.Viewer.OffersDefaultApp);
    });

    // E14-S09-T03 (MFC-502): the viewer's fade is motion too.
    [Fact]
    public Task Fades_NotWhileWindowsAnimationsAreOff() => TestApp.RunAsync(() =>
    {
        using var bed = new Bed(this);
        Assert.True(bed.Viewer.Fades);

        bed.Animations.AreAnimationsEnabled = false;

        Assert.False(bed.Viewer.Fades);
    });

    [Fact]
    public Task OpenInPlayer_AVideo_OpensWherePlaybackIs_LeavesFullScreenAndPauses() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this) { File = "video.mp4", Type = MediaType.Video };
        await bed.ShowAsync();
        var player = bed.ViewerPlayers.Player;
        player.SetState(PlaybackState.Playing, TimeSpan.FromMinutes(5));
        player.SetPosition(TimeSpan.FromSeconds(84));
        await TestWait.UntilAsync(() => bed.Viewer.Video!.Position == TimeSpan.FromSeconds(84), () => "the position");
        Assert.True(bed.Viewer.CanOpenInPlayer);
        Assert.Equal("Open in VLC", bed.Viewer.PlayerMenuText);

        await bed.Viewer.OpenInPlayerAsync();

        Assert.Equal(TimeSpan.FromSeconds(84), Assert.Single(bed.ExternalPlayers.Started).Start);
        Assert.False(bed.Regions.IsViewerFullScreen);
        Assert.Equal("Pause", player.Requests[^1]);
    });

    [Fact]
    public Task OpenInPlayer_APicture_DoesNothing() => TestApp.RunAsync(async () =>
    {
        using var bed = new Bed(this);
        await bed.ShowAsync();
        Assert.False(bed.Viewer.CanOpenInPlayer);

        await bed.Viewer.OpenInPlayerAsync();

        Assert.Empty(bed.ExternalPlayers.Started);
        Assert.True(bed.Regions.IsViewerFullScreen);
    });

    private sealed class Bed : ISender, IDisposable
    {
        private readonly ViewerViewModelTests test;
        private readonly string original;

        public Bed(ViewerViewModelTests test, int count = 3)
        {
            this.test = test;
            original = test.temp.Combine("original.png");
            WritePng(original, 400, 300);
            Source = new FakeResultSource(count);
            Selection = new SelectionModel(() => Source);
            Selection.KnownId = index => index >= 0 && index < Source.Ids.Count ? Source.Ids[index] : null;
            Selection.Reset(count);
            var thumbnails = new FakeThumbnailCache();
            var thumbnail = test.temp.Combine("thumbnail.png");
            WritePng(thumbnail, 64, 48);
            foreach (var id in Source.Ids)
            {
                thumbnails.Files[(id, Infrastructure.Abstractions.Thumbnails.ThumbnailSize.Large)] = thumbnail;
            }

            var loader = new ThumbnailLoader(new FakeBrowserSession(), thumbnails, new ThumbnailBitmapCache());
            var previews = new PreviewLoader(loader, new NoFiles(), new SkiaPreviewDecoder(new ImageConverter([])));
            var layout = new ShellLayout();
            PanelVideo = new VideoPlayerViewModel(PanelPlayers, null, null, layout, Localizer.Current, clock: Clock);
            Panel = new DetailsPanelViewModel(
                Selection,
                this,
                Regions,
                layout,
                previews,
                new CommandRegistry([], Localizer.Current, new FakeCapabilityGate()),
                Localizer.Current,
                () => throw new NotSupportedException(),
                video: PanelVideo,
                clock: Clock,
                results: Source);
            Viewer = new ViewerViewModel(
                this,
                previews,
                Regions,
                Settings,
                Panel,
                () => BrowserFocused++,
                Localizer.Current,
                new VideoPlayerViewModel(ViewerPlayers, null, null, null, Localizer.Current, clock: Clock),
                Clock,
                ejects: Ejects,
                selection: Selection,
                platform: Screen,
                results: () => Source,
                reveal: (id, keepSelection) =>
                {
                    Revealed.Add((id, keepSelection));
                    return Task.CompletedTask;
                },
                animations: Animations,
                player: CreateLauncher());
        }

        public FakeExternalPlayers ExternalPlayers { get; } = new();

        public FakeAnimationSettings Animations { get; } = new();

        public FakeResultSource Source { get; }

        public ScreenPlatform Screen { get; } = new();

        public SelectionModel Selection { get; }

        public ShellRegions Regions { get; } = new();

        public ManualClock Clock { get; } = new();

        public FakeSettingsService Settings { get; } = new();

        public FakeEjectNotifications Ejects { get; } = new();

        public FakePreviewPlayerFactory PanelPlayers { get; } = new();

        public FakePreviewPlayerFactory ViewerPlayers { get; } = new();

        public VideoPlayerViewModel PanelVideo { get; }

        public DetailsPanelViewModel Panel { get; }

        public ViewerViewModel Viewer { get; }

        public int BrowserFocused { get; private set; }

        public List<(Id<MediaItem> Id, bool KeepSelection)> Revealed { get; } = [];

        public HashSet<Id<MediaItem>> Removed { get; } = [];

        public Task DetailsGate { get; set; } = Task.CompletedTask;

        public string Shown => Viewer.Item!.Id == Source.Ids[0] ? "0" : Viewer.Item.Id == Source.Ids[1] ? "1" : "2";

        public string? File { get; init; }

        public MediaType Type { get; init; } = MediaType.Image;

        public bool Gone { get; init; }

        public ItemAvailability Availability { get; init; } = ItemAvailability.Available;

        private VideoPlayerLauncher CreateLauncher()
        {
            var settings = new InMemorySettingsStore();
            settings.SetValue(KnownSettings.VideoPlayer, VideoPlayerKind.Vlc);
            ExternalPlayers.Install(VideoPlayerKind.Vlc, @"C:\vlc.exe");
            return new VideoPlayerLauncher(Localizer.Current, settings, ExternalPlayers);
        }

        public void Select(int index) => _ = Selection.ApplyAsync(index, SelectionGesture.Replace);

        public async Task OpenAsync(int index)
        {
            Assert.True(await Viewer.OpenAsync(Source.Ids[index]));
            await Viewer.Sequencing;
        }

        // Opens the first item and lets its original or animation load.
        public async Task ShowAsync()
        {
            Assert.True(await Viewer.OpenAsync(Source.Ids[0]));
            var loading = Viewer.Loading;
            await TestWait.UntilAsync(
                () =>
                {
                    Clock.Advance(DetailsPanelViewModel.OriginalDelay);
                    return loading.IsCompleted;
                },
                () => "the item to load");
            await loading;
        }

        public void Dispose()
        {
            Viewer.Dispose();
            Panel.Dispose();
            PanelVideo.Dispose();
        }

        public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            switch ((object)request)
            {
                case GetFavoriteStateQuery:
                    return (TResponse)(object)false;
                case ToggleFavoriteCommand:
                    return (TResponse)(object)(bool?)true;
                case GetItemCollectionsQuery:
                    return (TResponse)(object)Array.Empty<ItemCollection>();
            }

            var query = Assert.IsType<GetItemDetailsQuery>((object)request);
            await DetailsGate;
            if (Gone || Removed.Contains(query.ItemId))
            {
                return default!;
            }

            var index = Source.Ids.ToList().IndexOf(query.ItemId);
            var path = original;
            if (File is not null)
            {
                // A video is only handed to the fake player, so any bytes do.
                path = test.temp.Combine(File);
                if (Type == MediaType.Video)
                {
                    System.IO.File.WriteAllBytes(path, [0]);
                }
                else
                {
                    System.IO.File.Copy(Path.Combine(SampleMedia.Directory, File), path, overwrite: true);
                }
            }

            var location = new ItemLocation(
                query.ItemId, new FileLocation(new FolderHandle(test.temp.Path, "Photos"), Path.GetFileName(path)), path, "Photos", Availability, null);
            var details = new ItemDetails(
                query.ItemId, $"IMG_{index}.png", "png", Type, 1000, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, MediaItemStatus.Indexed, null, location, null, null, null, []);
            return (TResponse)(object)details;
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default)
            where TRequest : IRequest => throw new NotSupportedException();

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        private static void WritePng(string path, int width, int height)
        {
            using var bitmap = new SKBitmap(width, height);
            bitmap.Erase(SKColors.SteelBlue);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = System.IO.File.Create(path);
            data.SaveTo(stream);
        }

        private sealed class NoFiles : IMediaFileSource
        {
            public Task<Stream> OpenReadAsync(FileLocation file, CancellationToken cancellationToken = default) =>
                Task.FromResult<Stream>(System.IO.File.OpenRead(Path.Combine(file.Folder.Id, file.RelativePath)));

            public string? GetPathInside(FolderHandle folder, FolderHandle parent) => throw new NotSupportedException();

            public Task<MediaFileStat?> GetStatAsync(FileLocation file, CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public Task<bool> IsAvailableAsync(FolderHandle folder, CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public IAsyncEnumerable<MediaFileStat> EnumerateFilesAsync(FolderHandle folder, string relativeDirectory = "", CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public IAsyncEnumerable<FolderScanEntry> ScanAsync(FolderHandle folder, FolderScanOptions options, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        }
    }
}
