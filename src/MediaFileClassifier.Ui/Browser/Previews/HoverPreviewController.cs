using System.ComponentModel;
using Avalonia.Threading;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels.Browser;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Browser.Previews;

/// <summary>
/// The grid's one hover preview (E14-S09): after the pointer rests on a tile for <see cref="RestDelay"/> it loads that
/// item's preview. The grid view says where the pointer is and when to <see cref="Stop"/>; this stops by itself when
/// the tile is given to another item, the full-screen viewer opens or animations are turned off. Use on the UI thread.
/// </summary>
public sealed partial class HoverPreviewController : IDisposable
{
    /// <summary>
    /// How long the pointer rests on a tile before its preview starts.
    /// </summary>
    public static readonly TimeSpan RestDelay = TimeSpan.FromMilliseconds(500);

    private readonly IReadOnlyList<IHoverPreviewSource> sources;
    private readonly ShellRegions regions;
    private readonly IAnimationSettings? animations;
    private readonly ISettingsStore? settings;
    private readonly ILogger logger;
    private readonly UiTimer rest;

    // Items whose preview failed, logged once each; of those, the ones that can't be decoded aren't tried again.
    private readonly HashSet<(Id<MediaItem> Item, DateTimeOffset Modified)> logged = [];
    private readonly HashSet<(Id<MediaItem> Item, DateTimeOffset Modified)> undecodable = [];

    private IHoverPreviewSource? source;
    private MediaItemSummary? item;
    private CancellationTokenSource? loading;

    /// <summary>
    /// Initializes a new instance of the <see cref="HoverPreviewController"/> class.
    /// </summary>
    /// <param name="sources">The kinds of preview.</param>
    /// <param name="regions">Tells when the full-screen viewer is open.</param>
    /// <param name="clock">Times the rest.</param>
    /// <param name="animations">The system's animation setting, or <see langword="null"/> where it can't be told.</param>
    /// <param name="logger">Logs previews that can't be loaded.</param>
    /// <param name="settings">Says whether previews are on; without one they are.</param>
    public HoverPreviewController(
        IEnumerable<IHoverPreviewSource> sources,
        ShellRegions regions,
        TimeProvider clock,
        IAnimationSettings? animations = null,
        ILogger<HoverPreviewController>? logger = null,
        ISettingsStore? settings = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(regions);
        this.sources = [.. sources];
        this.regions = regions;
        this.animations = animations;
        this.settings = settings;
        this.logger = logger ?? NullLogger<HoverPreviewController>.Instance;
        rest = new UiTimer(clock, RestDelay);
        rest.Tick += (_, _) =>
        {
            rest.Stop();
            _ = LoadAsync();
        };
        regions.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellRegions.Viewer))
            {
                StopIfNotAllowed();
            }
        };
        if (animations is not null)
        {
            animations.Changed += (_, _) => StopIfNotAllowed();
        }

        if (settings is not null)
        {
            settings.Changed += (_, e) =>
            {
                if (e.Setting != BrowserSettings.HoverPreviews)
                {
                    return;
                }

                if (Dispatcher.UIThread.CheckAccess())
                {
                    StopIfNotAllowed();
                }
                else
                {
                    Dispatcher.UIThread.Post(StopIfNotAllowed);
                }
            };
        }
    }

    /// <summary>
    /// Raised when <see cref="Preview"/> appears or goes. A preview that goes is disposed after the handlers ran.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Gets the tile the pointer rests on, when it has something to preview.
    /// </summary>
    public ThumbnailTileViewModel? Tile { get; private set; }

    /// <summary>
    /// Gets the preview playing on <see cref="Tile"/>, once it has loaded.
    /// </summary>
    public IHoverPreview? Preview { get; private set; }

    // E16-S06's reduced motion joins here.
    private bool IsAllowed => regions.Viewer is null && animations?.AreAnimationsEnabled != false
        && settings?.Get(BrowserSettings.HoverPreviews) != false;

    /// <summary>
    /// The pointer is on a tile. Moving within the same tile changes nothing.
    /// </summary>
    /// <param name="tile">The tile.</param>
    public void Rest(ThumbnailTileViewModel tile)
    {
        ArgumentNullException.ThrowIfNull(tile);
        if (ReferenceEquals(tile, Tile))
        {
            return;
        }

        Stop();
        if (!IsAllowed || tile.Item is not { } shown || shown.Status == MediaItemStatus.Missing || undecodable.Contains((shown.Id, shown.FileModifiedAt))
            || sources.FirstOrDefault(candidate => candidate.CanPreview(shown)) is not { } found)
        {
            return;
        }

        Tile = tile;
        item = shown;
        source = found;
        tile.PropertyChanged += OnTileChanged;
        rest.Start();
    }

    /// <summary>
    /// Ends the wait, the loading or the playing preview.
    /// </summary>
    public void Stop()
    {
        rest.Stop();
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
        if (Tile is { } tile)
        {
            tile.PropertyChanged -= OnTileChanged;
        }

        Tile = null;
        item = null;
        source = null;
        if (Preview is { } preview)
        {
            Preview = null;
            Changed?.Invoke(this, EventArgs.Empty);
            preview.Dispose();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Stop();
        rest.Dispose();
    }

    [LoggerMessage(LogLevel.Warning, "Couldn't preview {FileName}.")]
    private static partial void LogPreviewFailed(ILogger logger, string fileName, Exception exception);

    private void StopIfNotAllowed()
    {
        if (!IsAllowed)
        {
            Stop();
        }
    }

    // A tile is given to another item as the grid scrolls or the results change; a reload of the same one plays on.
    private void OnTileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ThumbnailTileViewModel.Item)
            && (Tile?.Item is not { } shown || shown.Id != item?.Id || shown.Status == MediaItemStatus.Missing))
        {
            Stop();
        }
    }

    private async Task LoadAsync()
    {
        if (source is not { } from || item is not { } wanted)
        {
            return;
        }

        var cancellation = loading = new CancellationTokenSource();
        var token = cancellation.Token;
        IHoverPreview? loaded;
        try
        {
            loaded = await from.LoadAsync(wanted, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A corrupt or locked file leaves the still thumbnail. A locked or unreachable one may open next time.
            if (!token.IsCancellationRequested)
            {
                if (ex is InvalidDataException)
                {
                    undecodable.Add((wanted.Id, wanted.FileModifiedAt));
                }

                if (logged.Add((wanted.Id, wanted.FileModifiedAt)))
                {
                    LogPreviewFailed(logger, wanted.FileName, ex);
                }
            }

            return;
        }

        if (token.IsCancellationRequested)
        {
            loaded?.Dispose();
            return;
        }

        if (loaded is not null)
        {
            Preview = loaded;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
