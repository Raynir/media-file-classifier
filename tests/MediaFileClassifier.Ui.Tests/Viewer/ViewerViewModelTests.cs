using Avalonia;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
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
using MediatR;
using SkiaSharp;

namespace MediaFileClassifier.Ui.Tests.Viewer;

public sealed class ViewerViewModelTests : IDisposable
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

    private sealed class Bed : ISender, IDisposable
    {
        private readonly ViewerViewModelTests test;
        private readonly string original;

        public Bed(ViewerViewModelTests test)
        {
            this.test = test;
            original = test.temp.Combine("original.png");
            WritePng(original, 400, 300);
            Source = new FakeResultSource(3);
            Selection = new SelectionModel(() => Source);
            Selection.KnownId = index => index >= 0 && index < Source.Ids.Count ? Source.Ids[index] : null;
            Selection.Reset(3);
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
                ejects: Ejects);
        }

        public FakeResultSource Source { get; }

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

        public string? File { get; init; }

        public MediaType Type { get; init; } = MediaType.Image;

        public bool Gone { get; init; }

        public void Select(int index) => _ = Selection.ApplyAsync(index, SelectionGesture.Replace);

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

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            var query = Assert.IsType<GetItemDetailsQuery>(request);
            if (Gone)
            {
                return Task.FromResult(default(TResponse)!);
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
                query.ItemId, new FileLocation(new FolderHandle(test.temp.Path, "Photos"), Path.GetFileName(path)), path, "Photos", ItemAvailability.Available, null);
            var details = new ItemDetails(
                query.ItemId, $"IMG_{index}.png", "png", Type, 1000, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, MediaItemStatus.Indexed, null, location, null, null, null, []);
            return Task.FromResult((TResponse)(object)details);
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
