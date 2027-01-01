using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Abstractions.Frames;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Browser.Previews;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.UseCases.Browsing.ItemKeyframes;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.Tests.Browser;

// E14-S09-T02 (MFC-499): a hovered video shows its keyframe pictures one after another.
public sealed class KeyframeFlipBookSourceTests
{
    [Theory]
    [InlineData(MediaType.Video, false, true, true)]
    [InlineData(MediaType.Video, true, true, true)]
    [InlineData(MediaType.Video, false, false, false)]
    [InlineData(MediaType.AnimatedImage, false, true, false)]
    [InlineData(MediaType.Image, false, true, false)]
    public void CanPreview_OnlyVideos_WhenThereArePictures(MediaType type, bool offline, bool hasPictures, bool expected)
    {
        var item = Video() with { MediaType = type, IsFolderOffline = offline };
        var source = new KeyframeFlipBookSource(new Keyframes(0), hasPictures ? new Bed().Loader : null, new ManualClock());

        Assert.Equal(expected, source.CanPreview(item));
    }

    [Fact]
    public Task Load_ShowsThePicturesInTurn_AndStartsAgain() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed();
        using var preview = await bed.Load(3);
        Assert.NotNull(preview);
        await bed.AllLoaded(3);

        Assert.Equal(3, Parts(preview).Count);
        var shown = new List<int> { bed.Shown(preview) };
        for (var step = 0; step < 3; step++)
        {
            bed.Advance(KeyframeFlipBookSource.PictureTime);
            shown.Add(bed.Shown(preview));
        }

        Assert.Equal([0, 1, 2, 0], shown);
    });

    [Fact]
    public Task Load_WaitsAtTheLastLoadedPicture_UntilTheNextIsThere() => TestApp.RunAsync(async () =>
    {
        using var gate = new ManualResetEventSlim();
        var bed = new Bed { Held = (2, gate) };
        using var preview = await bed.Load(3);
        Assert.NotNull(preview);

        bed.Advance(KeyframeFlipBookSource.PictureTime);
        bed.Advance(KeyframeFlipBookSource.PictureTime);
        Assert.Equal(1, bed.Shown(preview));

        gate.Set();
        await bed.AllLoaded(3);
        await TestWait.UntilAsync(
            () =>
            {
                bed.Advance(KeyframeFlipBookSource.PictureTime);
                return bed.Shown(preview) == 2;
            },
            () => "the last picture to be shown");
    });

    [Fact]
    public Task Load_MarksTheShownPicturesPart() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed();
        using var preview = await bed.Load(2);
        Assert.NotNull(preview);
        var window = new Window { Width = 200, Height = 200, Content = preview.View };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var parts = Parts(preview);
        var first = parts[0].Background;
        var second = parts[1].Background;
        bed.Advance(KeyframeFlipBookSource.PictureTime);

        Assert.NotEqual(first, second);
        Assert.Equal(second, parts[0].Background);
        Assert.Equal(first, parts[1].Background);
        window.Close();
    });

    [Fact]
    public Task Load_SpreadsSixteenOverALongVideo() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed();
        using var preview = await bed.Load(31);
        Assert.NotNull(preview);
        await bed.AllLoaded(KeyframeFlipBookSource.MaxPictures);

        Assert.Equal(KeyframeFlipBookSource.MaxPictures, Parts(preview).Count);
        Assert.Equal(Enumerable.Range(0, 16).Select(position => position * 2), bed.Asked.Order());
    });

    [Fact]
    public Task Load_SkipsAMissingOrDamagedPicture_AndLogsTheVideoOnce() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed { Missing = { 1 }, Damaged = { 2 } };
        var item = Video();

        for (var hover = 0; hover < 2; hover++)
        {
            using var preview = await bed.Load(4, item);
            Assert.NotNull(preview);
            await TestWait.UntilAsync(() => Parts(preview).Count == 2, () => "the failed pictures to leave the line");
            await TestWait.UntilAsync(() => bed.Asked.Count == (hover + 1) * 4, () => "every picture to be tried");
            await TestWait.UntilAsync(() => bed.Decoded >= 2, () => "the pictures to be there");

            var shown = new List<int> { bed.Shown(preview) };
            bed.Advance(KeyframeFlipBookSource.PictureTime);
            shown.Add(bed.Shown(preview));
            Assert.Equal([0, 3], shown);
        }

        Assert.Single(bed.Warnings);
    });

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(3, true)]
    public Task Load_GivesNothing_WithFewerThanTwoPictures(int keyframes, bool failing) => TestApp.RunAsync(async () =>
    {
        var bed = new Bed();
        if (failing)
        {
            bed.Missing.UnionWith([1, 2]);
        }

        Assert.Null(await bed.Load(keyframes));
        Assert.Equal(failing ? 1 : 0, bed.Warnings.Count);
    });

    [Fact]
    public Task Dispose_StopsTheLoop_AndLetsThePicturesGo() => TestApp.RunAsync(async () =>
    {
        var bed = new Bed();
        var preview = await bed.Load(3);
        Assert.NotNull(preview);
        var image = Picture(preview);

        preview.Dispose();
        preview.Dispose();
        bed.Advance(KeyframeFlipBookSource.PictureTime);

        Assert.Null(image.Source);
    });

    private static MediaItemSummary Video() => FakeResultSource.Summary(Id<MediaItem>.New(), 0) with { MediaType = MediaType.Video };

    private static Panel Content(IHoverPreview preview) => Assert.IsType<Panel>(Assert.IsType<Border>(preview.View).Child);

    private static Image Picture(IHoverPreview preview) => Assert.IsType<Image>(Content(preview).Children[0]);

    private static List<Border> Parts(IHoverPreview preview) =>
        [.. Assert.IsType<Grid>(Content(preview).Children[1]).Children.Cast<Border>()];

    private sealed class Bed : IKeyframeThumbnails
    {
        private readonly List<int> asked = [];
        private readonly Dictionary<Bitmap, int> bitmaps = [];

        public Bed()
        {
            Loader = new KeyframePictureLoader(new FakeBrowserSession(), this, new ThumbnailBitmapCache(1024 * 1024, 4, Decode));
        }

        public KeyframePictureLoader Loader { get; }

        public ManualClock Clock { get; } = new();

        public HashSet<int> Missing { get; } = [];

        public HashSet<int> Damaged { get; } = [];

        // The picture whose decoding waits for the gate.
        public (int Index, ManualResetEventSlim Gate)? Held { get; init; }

        public List<string> Warnings { get; } = [];

        public IReadOnlyList<int> Asked
        {
            get
            {
                lock (asked)
                {
                    return [.. asked];
                }
            }
        }

        public int Decoded
        {
            get
            {
                lock (bitmaps)
                {
                    return bitmaps.Count;
                }
            }
        }

        public Task<IHoverPreview?> Load(int keyframes, MediaItemSummary? item = null)
        {
            source ??= new KeyframeFlipBookSource(new Keyframes(keyframes), Loader, Clock, new WarningLog(Warnings));
            return source.LoadAsync(item ?? Video(), TestContext.Current.CancellationToken);
        }

        private KeyframeFlipBookSource? source;

        public Task AllLoaded(int count) => TestWait.UntilAsync(() => Decoded == count, () => "the pictures to be decoded");

        public int Shown(IHoverPreview preview)
        {
            lock (bitmaps)
            {
                return bitmaps[Assert.IsAssignableFrom<Bitmap>(Picture(preview).Source)];
            }
        }

        public void Advance(TimeSpan time)
        {
            Clock.Advance(time);
            Dispatcher.UIThread.RunJobs();
        }

        public Task StoreAsync(LibraryLayout library, Id<MediaItem> itemId, IReadOnlyList<SampledFrame> frames, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public string? Find(LibraryLayout library, Id<MediaItem> itemId, int index)
        {
            lock (asked)
            {
                asked.Add(index);
            }

            return Missing.Contains(index) ? null : $"{itemId}-{index}";
        }

        private Bitmap? Decode(string path)
        {
            var index = int.Parse(path[(path.LastIndexOf('-') + 1)..], System.Globalization.CultureInfo.InvariantCulture);
            if (Held is { } held && held.Index == index)
            {
                held.Gate.Wait(TimeSpan.FromSeconds(30));
            }

            if (Damaged.Contains(index))
            {
                return null;
            }

            var bitmap = new WriteableBitmap(new PixelSize(2, 2), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            lock (bitmaps)
            {
                bitmaps[bitmap] = index;
            }

            return bitmap;
        }
    }

    private sealed class Keyframes(int count) : FakeSender
    {
        protected override object? Handle(object request)
        {
            Assert.IsType<GetItemKeyframesQuery>(request);
            return (IReadOnlyList<KeyframeMarker>)
                [.. Enumerable.Range(0, count).Select(index => new KeyframeMarker(Id<Keyframe>.New(), index, TimeSpan.FromSeconds(index)))];
        }
    }

    private sealed class WarningLog(List<string> warnings) : ILogger<KeyframeFlipBookSource>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => warnings.Add(formatter(state, exception));
    }
}
