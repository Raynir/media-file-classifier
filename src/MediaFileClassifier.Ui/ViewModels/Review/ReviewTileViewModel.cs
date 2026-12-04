using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.UseCases.Review.GetReviewTiles;

namespace MediaFileClassifier.Ui.ViewModels.Review;

/// <summary>
/// One tile of the review grid (E08-S04-T01, D633): the thumbnail with a corner checkbox, and under it the AI title, up
/// to <see cref="MaxTags"/> tag chips and "+N" for the rest.
/// </summary>
public sealed partial class ReviewTileViewModel : ObservableObject
{
    /// <summary>
    /// The number of tag chips a tile shows before "+N".
    /// </summary>
    public const int MaxTags = 3;

    private readonly ThumbnailLoader loader;
    private readonly Localizer localizer;
    private CancellationTokenSource? loading;
    private ThumbnailLease? lease;
    private ThumbnailSize loadedSize;
    private bool loadFinished;

    /// <summary>
    /// Initializes a new instance of the <see cref="ReviewTileViewModel"/> class.
    /// </summary>
    /// <param name="data">What the tile shows.</param>
    /// <param name="position">The item's place in the queue.</param>
    /// <param name="before">The place of the item before it on the page (or the page's own start), so Single review can
    /// start at this item.</param>
    /// <param name="loader">Loads thumbnails.</param>
    /// <param name="localizer">UI strings.</param>
    /// <param name="width">The tile width.</param>
    public ReviewTileViewModel(
        ReviewTileData data,
        ReviewQueuePosition position,
        ReviewQueuePosition? before,
        ThumbnailLoader loader,
        Localizer localizer,
        double width)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(position);

        Data = data;
        Position = position;
        Before = before;
        this.loader = loader;
        this.localizer = localizer;
        Width = width;
    }

    /// <summary>
    /// Gets what the tile shows.
    /// </summary>
    public ReviewTileData Data { get; }

    /// <summary>
    /// Gets the item's place in the queue.
    /// </summary>
    public ReviewQueuePosition Position { get; }

    /// <summary>
    /// Gets the place to start the queue after to begin at this item.
    /// </summary>
    public ReviewQueuePosition? Before { get; }

    /// <summary>
    /// Gets the item.
    /// </summary>
    public Id<MediaItem> Id => Data.Summary.Id;

    /// <summary>
    /// Gets or sets the tile width; the picture is a square of the same size.
    /// </summary>
    [ObservableProperty]
    public partial double Width { get; set; }

    /// <summary>
    /// Gets the title line: the AI title, or the file name when there is none.
    /// </summary>
    public string Title => Data.Title ?? Data.Summary.FileName;

    /// <summary>
    /// Gets a value indicating whether the title is the file name (shown muted).
    /// </summary>
    public bool IsTitleMuted => Data.Title is null;

    /// <summary>
    /// Gets the tags the tile shows.
    /// </summary>
    public IReadOnlyList<ReviewTileTag> VisibleTags => [.. Data.Tags.Take(MaxTags)];

    /// <summary>
    /// Gets the "+N" text for the tags that do not fit, or <see langword="null"/>.
    /// </summary>
    public string? MoreText => Data.Tags.Count > MaxTags ? "+" + Format.Number(Data.Tags.Count - MaxTags) : null;

    /// <summary>
    /// Gets a value indicating whether the item has no tags.
    /// </summary>
    public bool HasNoTags => Data.Tags.Count == 0;

    /// <summary>
    /// Gets the badges of the item (Offline, Duplicate and so on), as in the browser grid.
    /// </summary>
    public IReadOnlyList<TileBadge> Badges => TileBadge.For(Data.Summary);

    /// <summary>
    /// Gets a value indicating whether the item is a video.
    /// </summary>
    public bool IsVideo => Data.Summary.MediaType == MediaType.Video;

    /// <summary>
    /// Gets a value indicating whether the item's file is not available: the tile is dimmed and cannot be accepted.
    /// </summary>
    public bool IsOffline => Data.Summary is { IsFolderOffline: true } or { Status: MediaItemStatus.Missing };

    /// <summary>
    /// Gets a value indicating whether the item has no picture to show.
    /// </summary>
    public bool IsNoPreview => Thumbnail is null && (Data.Summary.ThumbnailFailed || loadFinished);

    /// <summary>
    /// Gets why the tile cannot be accepted, or <see langword="null"/> when the item is available.
    /// </summary>
    public string? OfflineReason => IsOffline ? localizer.Get("ReviewGrid_OfflineTile") : null;

    /// <summary>
    /// Gets the text of the tooltip: the title, the description, every tag and the model.
    /// </summary>
    public string ToolTipText
    {
        get
        {
            var lines = new List<string> { Title };
            if (OfflineReason is { } reason)
            {
                lines.Add(reason);
            }

            if (!string.IsNullOrWhiteSpace(Data.Description))
            {
                lines.Add(Data.Description);
            }

            if (Data.Tags.Count > 0)
            {
                lines.Add(string.Join(", ", Data.Tags.Select(tag => tag.Value)));
            }

            if (Data.Model is not null)
            {
                lines.Add(localizer.Format("ReviewGrid_Model", Data.Model));
            }

            return string.Join(Environment.NewLine, lines);
        }
    }

    /// <summary>
    /// Gets the accessible name of the tile's checkbox: "Select {title}".
    /// </summary>
    public string SelectName => localizer.Format("ReviewGrid_SelectName", Title);

    /// <summary>
    /// Gets the picture, or <see langword="null"/> while it loads or when there is none.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNoPreview))]
    public partial IImage? Thumbnail { get; private set; }

    /// <summary>
    /// Gets or sets a value indicating whether the tile is selected.
    /// </summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the tile has the keyboard focus.
    /// </summary>
    [ObservableProperty]
    public partial bool IsFocused { get; set; }

    /// <summary>
    /// Loads the picture, when it is not loaded at this size yet. Called when the tile appears on screen.
    /// </summary>
    /// <param name="size">The thumbnail size to load.</param>
    public void Load(ThumbnailSize size)
    {
        if (Environment.GetEnvironmentVariable("MFC_NO_THUMBS") is not null || Data.Summary.ThumbnailFailed)
        {
            return;
        }

        if ((Thumbnail is not null || loading is not null) && size == loadedSize)
        {
            return;
        }

        Clear();
        loadedSize = size;
        _ = LoadAsync(size);
    }

    /// <summary>
    /// Stops loading and lets go of the picture, e.g. when the tile scrolled away or left the page.
    /// </summary>
    public void Clear()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
        Thumbnail = null;
        loadFinished = false;
        lease?.Dispose();
        lease = null;
    }

    private async Task LoadAsync(ThumbnailSize size)
    {
        var cancellation = new CancellationTokenSource();
        loading = cancellation;
        ThumbnailLease? loaded;
        try
        {
            loaded = await loader.LoadAsync(Data.Summary, size, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (cancellation.IsCancellationRequested || !ReferenceEquals(loading, cancellation))
        {
            loaded?.Dispose();
            return;
        }

        loading = null;
        cancellation.Dispose();
        lease = loaded;
        loadFinished = true;
        Thumbnail = loaded?.Bitmap;
        OnPropertyChanged(nameof(IsNoPreview));
    }
}
