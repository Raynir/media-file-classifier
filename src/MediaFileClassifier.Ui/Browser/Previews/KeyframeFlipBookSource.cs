using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.Browsing.ItemKeyframes;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Browser.Previews;

/// <summary>
/// Shows an analysed video's keyframe pictures one after another, in time order and then again (E14-S09). It never
/// opens the video itself, so it also plays for a video in an offline folder.
/// </summary>
public sealed partial class KeyframeFlipBookSource : IHoverPreviewSource
{
    /// <summary>
    /// The most pictures a loop shows; a video with more shows this many, spread evenly over them.
    /// </summary>
    public const int MaxPictures = 16;

    /// <summary>
    /// How long each picture stays.
    /// </summary>
    public static readonly TimeSpan PictureTime = TimeSpan.FromMilliseconds(700);

    private readonly ISender sender;
    private readonly KeyframePictureLoader? pictures;
    private readonly TimeProvider clock;
    private readonly ILogger logger;

    // Videos with a missing or damaged picture, which is logged once.
    private readonly HashSet<(Id<MediaItem> Item, DateTimeOffset Modified)> logged = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="KeyframeFlipBookSource"/> class.
    /// </summary>
    /// <param name="sender">Reads which keyframes a video has.</param>
    /// <param name="pictures">Loads their pictures; <see langword="null"/> when the host has none.</param>
    /// <param name="clock">Times the pictures.</param>
    /// <param name="logger">Logs pictures that can't be loaded.</param>
    public KeyframeFlipBookSource(ISender sender, KeyframePictureLoader? pictures, TimeProvider clock, ILogger<KeyframeFlipBookSource>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(clock);
        this.sender = sender;
        this.pictures = pictures;
        this.clock = clock;
        this.logger = logger ?? NullLogger<KeyframeFlipBookSource>.Instance;
    }

    /// <inheritdoc />
    public bool CanPreview(MediaItemSummary item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return pictures is not null && item.MediaType == MediaType.Video;
    }

    /// <inheritdoc />
    public async Task<IHoverPreview?> LoadAsync(MediaItemSummary item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (pictures is null)
        {
            return null;
        }

        var keyframes = await sender.Send(new GetItemKeyframesQuery(item.Id), cancellationToken);
        if (keyframes.Count < 2)
        {
            return null;
        }

        var book = new FlipBook(this, item, Spread(keyframes), clock);
        var started = false;
        try
        {
            // It starts as soon as two pictures are there; the rest follow while it plays.
            while (book.PictureCount < 2 && await book.LoadNextAsync(cancellationToken))
            {
            }

            if (book.PictureCount < 2)
            {
                return null;
            }

            started = true;
            book.Start();
            return book;
        }
        finally
        {
            if (!started)
            {
                book.Dispose();
            }
        }
    }

    // The first and the last, and evenly between them.
    private static List<int> Spread(IReadOnlyList<KeyframeMarker> keyframes)
    {
        if (keyframes.Count <= MaxPictures)
        {
            return [.. keyframes.Select(keyframe => keyframe.Index)];
        }

        var step = (keyframes.Count - 1) / (double)(MaxPictures - 1);
        return [.. Enumerable.Range(0, MaxPictures).Select(position => keyframes[(int)Math.Round(position * step)].Index)];
    }

    [LoggerMessage(LogLevel.Warning, "A keyframe picture of {FileName} is missing or damaged.")]
    private static partial void LogPictureMissing(ILogger logger, string fileName);

    [LoggerMessage(LogLevel.Warning, "Couldn't load the keyframe pictures of {FileName}.")]
    private static partial void LogLoadFailed(ILogger logger, string fileName, Exception exception);

    private sealed class FlipBook : IHoverPreview
    {
        private readonly KeyframeFlipBookSource source;
        private readonly MediaItemSummary item;
        private readonly List<int> indexes;
        private readonly List<ThumbnailLease> loaded = [];
        private readonly CancellationTokenSource disposal = new();
        private readonly UiTimer timer;
        private readonly Image image = new() { Stretch = Stretch.Uniform };
        private readonly Grid line = new() { Height = 2, VerticalAlignment = VerticalAlignment.Bottom };
        private int next;
        private int tried;
        private int shown;
        private bool isDisposed;

        public FlipBook(KeyframeFlipBookSource source, MediaItemSummary item, List<int> indexes, TimeProvider clock)
        {
            this.source = source;
            this.item = item;
            this.indexes = indexes;
            timer = new UiTimer(clock, PictureTime);
            timer.Tick += (_, _) => Advance();
            for (var part = 0; part < indexes.Count; part++)
            {
                AddPart();
            }

            var content = new Panel { Children = { image, line } };
            var background = new Border { Child = content };
            background[!Border.BackgroundProperty] = new DynamicResourceExtension("Brush.Surface.Tile");
            View = background;
        }

        public Control View { get; }

        public int PictureCount => loaded.Count;

        public void Start()
        {
            Show(0);
            timer.Start();
            _ = LoadRestAsync();
        }

        // Tries the next picture; false when there is none left to try.
        public async Task<bool> LoadNextAsync(CancellationToken cancellationToken)
        {
            if (next >= indexes.Count)
            {
                return false;
            }

            var lease = await source.pictures!.LoadAsync(item.Id, indexes[next++], cancellationToken);
            if (isDisposed)
            {
                lease?.Dispose();
                return false;
            }

            tried++;
            if (lease is not null)
            {
                loaded.Add(lease);
                return true;
            }

            // The line has one part for each picture that can be shown.
            line.Children.RemoveAt(line.Children.Count - 1);
            line.ColumnDefinitions.RemoveAt(line.ColumnDefinitions.Count - 1);
            if (source.logged.Add((item.Id, item.FileModifiedAt)))
            {
                LogPictureMissing(source.logger, item.FileName);
            }

            return true;
        }

        public void Dispose()
        {
            if (isDisposed)
            {
                return;
            }

            isDisposed = true;
            disposal.Cancel();
            disposal.Dispose();
            timer.Dispose();
            image.Source = null;
            foreach (var lease in loaded)
            {
                lease.Dispose();
            }

            loaded.Clear();
        }

        private async Task LoadRestAsync()
        {
            var token = disposal.Token;
            try
            {
                while (!isDisposed && await LoadNextAsync(token))
                {
                }
            }
            catch (OperationCanceledException)
            {
                // Disposed.
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The loop goes on with the pictures it has.
                LogLoadFailed(source.logger, item.FileName, ex);
            }
        }

        // At the last loaded picture, it waits for the next while there is one to come.
        private void Advance()
        {
            if (shown + 1 < loaded.Count)
            {
                Show(shown + 1);
            }
            else if (tried == indexes.Count)
            {
                Show(0);
            }
        }

        private void Show(int position)
        {
            shown = position;
            image.Source = loaded[position].Bitmap;
            for (var part = 0; part < line.Children.Count; part++)
            {
                var brush = part == position ? "Brush.Overlay.Foreground" : "Brush.Overlay.Background";
                ((Border)line.Children[part])[!Border.BackgroundProperty] = new DynamicResourceExtension(brush);
            }
        }

        private void AddPart()
        {
            var part = new Border { Margin = new Avalonia.Thickness(1, 0) };
            Grid.SetColumn(part, line.ColumnDefinitions.Count);
            line.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            line.Children.Add(part);
        }
    }
}
