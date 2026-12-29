using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;

namespace MediaFileClassifier.Domain.Libraries;

/// <summary>
/// Settings stored inside a library, so they travel with it to another device. App-level settings live elsewhere.
/// </summary>
public sealed record LibrarySettings
{
    /// <summary>
    /// The default thumbnail tile width in the media browser, in device-independent pixels.
    /// </summary>
    public const int DefaultThumbnailTileSize = 160;

    /// <summary>
    /// The default <see cref="EmbeddingSwitchThreshold"/>: search switches to a new embedding model once 95% of the
    /// items searched with the old one have its vectors too (E06-S07-T05).
    /// </summary>
    public const double DefaultEmbeddingSwitchThreshold = 0.95;

    /// <summary>
    /// The default <see cref="ConfidenceThreshold"/>: AI values below 50% confidence are highlighted.
    /// </summary>
    public const double DefaultConfidenceThreshold = 0.5;

    /// <summary>
    /// The default <see cref="ReviewPageSize"/> of the review grid (E08-S04).
    /// </summary>
    public const int DefaultReviewPageSize = 100;

    /// <summary>
    /// The default <see cref="ReviewTileSize"/> of the review grid: wider than the browser's, to give the tags room.
    /// </summary>
    public const int DefaultReviewTileSize = 200;

    private readonly double confidenceThreshold = DefaultConfidenceThreshold;
    private readonly AnalysisProfile analysisProfile = AnalysisProfile.Default;
    private readonly double embeddingSwitchThreshold = DefaultEmbeddingSwitchThreshold;
    private readonly string lastFilters = string.Empty;
    private readonly string collectionsExpanded = string.Empty;
    private readonly string tagsSort = string.Empty;
    private readonly IReadOnlyList<ResourcePool> pausedPools = [];
    private readonly int retainedPreviousRuns = 1;
    private readonly IReadOnlyList<SidecarFolder> sidecarFolders = [];
    private readonly int thumbnailTileSize = DefaultThumbnailTileSize;
    private readonly int reviewPageSize = DefaultReviewPageSize;
    private readonly int reviewTileSize = DefaultReviewTileSize;

    /// <summary>
    /// Gets a value indicating whether new items are analyzed automatically after import (spec 1.4).
    /// </summary>
    public bool AnalyzeAutomatically { get; init; } = true;

    /// <summary>
    /// Gets the embedding model search uses. Only its vectors are searched; during a model migration the new
    /// model's vectors are built alongside, and this switches once enough items have them (E06-S07-T05).
    /// </summary>
    public Id<ModelRegistration>? ActiveSearchModelId { get; init; }

    /// <summary>
    /// Gets the share of the items with vectors of <see cref="ActiveSearchModelId"/> that must also have vectors of
    /// the current embedding model before search switches to it (E06-S07-T05), from above 0 to 1.
    /// </summary>
    public double EmbeddingSwitchThreshold
    {
        get => embeddingSwitchThreshold;
        init
        {
            if (!(value > 0 && value <= 1))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "The threshold must be above 0 and at most 1.");
            }

            embeddingSwitchThreshold = value;
        }
    }

    /// <summary>
    /// Gets which analyzers run, in which order, and with which providers, models and options (E06-S01-T01).
    /// </summary>
    public AnalysisProfile AnalysisProfile
    {
        get => analysisProfile;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            analysisProfile = value;
        }
    }

    /// <summary>
    /// Gets how many previous analysis runs are kept per item and analyzer, besides the active one (D020).
    /// Zero keeps only the active run.
    /// </summary>
    /// <remarks>
    /// One previous run costs roughly as much as the active AI layer: about 4–5 KB per item, or 0.4–0.5 GB
    /// for a 100k-item library. See "Storage cost of a previous run" in docs/domain-model.md.
    /// </remarks>
    public int RetainedPreviousRuns
    {
        get => retainedPreviousRuns;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            retainedPreviousRuns = value;
        }
    }

    /// <summary>
    /// Gets the order by a custom field last used while searching, as the search's own text, or an empty string if the
    /// order was another one. It's kept per library because a custom field belongs to one (E07-S06).
    /// </summary>
    public string SearchFieldSort { get; init; } = string.Empty;

    /// <summary>
    /// Gets the order by a custom field last used while browsing, like <see cref="SearchFieldSort"/>.
    /// </summary>
    public string BrowseFieldSort { get; init; } = string.Empty;

    /// <summary>
    /// Gets the filters in force when the library was last used, as the search's own JSON, or an empty string if none
    /// were saved. They're kept per library because folders and tags belong to one (D314).
    /// </summary>
    public string LastFilters
    {
        get => lastFilters;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            lastFilters = value;
        }
    }

    /// <summary>
    /// Gets the collections that are expanded in the navigation panel's tree (E11-S04), as their IDs separated by
    /// commas, or an empty string if none are. Kept per library because collections belong to one (D706).
    /// </summary>
    public string CollectionsExpanded
    {
        get => collectionsExpanded;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            collectionsExpanded = value;
        }
    }

    /// <summary>
    /// Gets the order of the Tags page's list (E07-S05-T01), or an empty string for the default.
    /// </summary>
    public string TagsSort
    {
        get => tagsSort;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            tagsSort = value;
        }
    }

    /// <summary>
    /// Gets how alike items must look to be grouped as visual near-duplicates (E12-S02-T03). It's stored only when
    /// loose.
    /// </summary>
    public VisualDuplicateSensitivity VisualDuplicateSensitivity { get; init; }

    /// <summary>
    /// Gets a value indicating whether opening the library runs a quick sync of its Online folders (E04-S03). It's stored
    /// only when turned off.
    /// </summary>
    public bool QuickSyncOnOpen { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether the library's folders are monitored for changes (E04-S06). It's stored only when
    /// turned off.
    /// </summary>
    public bool MonitoringEnabled { get; init; } = true;

    /// <summary>
    /// Gets the confidence below which an AI value is highlighted as low (E08-S05-T02, DNEW-16), from 0 to 1. It's stored
    /// only when it isn't <see cref="DefaultConfidenceThreshold"/>.
    /// </summary>
    public double ConfidenceThreshold
    {
        get => confidenceThreshold;
        init
        {
            if (!(value >= 0 && value <= 1))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "The threshold must be from 0 to 1.");
            }

            confidenceThreshold = value;
        }
    }

    /// <summary>
    /// Gets whether all processing was paused when the library was last used (E05-S05-T03). It's restored when the
    /// library opens if the app setting to keep processing paused after a restart is on.
    /// </summary>
    public bool ProcessingPaused { get; init; }

    /// <summary>
    /// Gets the resource pools paused on their own when the library was last used (E05-S05-T03), restored like
    /// <see cref="ProcessingPaused"/>.
    /// </summary>
    public IReadOnlyList<ResourcePool> PausedPools
    {
        get => pausedPools;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            pausedPools = value;
        }
    }

    /// <summary>
    /// Gets the media browser's last thumbnail tile width, in device-independent pixels. The grid remembers it per
    /// library, and there's no separate default setting (D050). The grid keeps it within its own range.
    /// </summary>
    public int ThumbnailTileSize
    {
        get => thumbnailTileSize;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            thumbnailTileSize = value;
        }
    }

    /// <summary>
    /// Gets how many queue items a page of the review grid holds (E08-S04, D635): 50, 100 or 200. Stored per library, and
    /// only when it isn't <see cref="DefaultReviewPageSize"/>.
    /// </summary>
    public int ReviewPageSize
    {
        get => reviewPageSize;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            reviewPageSize = value;
        }
    }

    /// <summary>
    /// Gets the review grid's tile width, in device-independent pixels (E08-S04). Stored per library, and only when it
    /// isn't <see cref="DefaultReviewTileSize"/>. The grid keeps it within its own range.
    /// </summary>
    public int ReviewTileSize
    {
        get => reviewTileSize;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            reviewTileSize = value;
        }
    }

    /// <summary>
    /// Gets how long the edit history is kept (D1170).
    /// </summary>
    public HistoryRetention HistoryRetention { get; init; }

    /// <summary>
    /// Gets a value indicating whether XMP sidecars are written next to the media files (E07-S10). A folder can differ,
    /// see <see cref="SidecarFolders"/>.
    /// </summary>
    public bool SidecarsEnabled { get; init; }

    /// <summary>
    /// Gets a value indicating whether a new file's title, description and keywords are taken from an XMP sidecar next to
    /// it (E07-S10-T05). It doesn't depend on <see cref="SidecarsEnabled"/>.
    /// </summary>
    public bool ReadsSidecars { get; init; } = true;

    /// <summary>
    /// Gets the sidecar choice and progress of folders. A folder that isn't listed follows <see cref="SidecarsEnabled"/>.
    /// </summary>
    public IReadOnlyList<SidecarFolder> SidecarFolders
    {
        get => sidecarFolders;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            sidecarFolders = value;
        }
    }

    /// <summary>
    /// Gets the sidecar choice and progress of one folder.
    /// </summary>
    /// <param name="folderId">The folder.</param>
    /// <returns>The entry, or a new one that follows the library.</returns>
    public SidecarFolder GetSidecarFolder(Id<IndexedFolder> folderId) =>
        sidecarFolders.FirstOrDefault(folder => folder.FolderId == folderId) ?? new SidecarFolder(folderId);

    /// <summary>
    /// Tells whether the files of a folder get sidecars.
    /// </summary>
    /// <param name="folderId">The folder.</param>
    /// <returns><c>true</c> if sidecars are written.</returns>
    public bool WritesSidecars(Id<IndexedFolder> folderId) => GetSidecarFolder(folderId).Mode switch
    {
        SidecarMode.On => true,
        SidecarMode.Off => false,
        _ => SidecarsEnabled,
    };

    /// <summary>
    /// Replaces the entry of one folder. An entry that says no more than the default is dropped.
    /// </summary>
    /// <param name="folder">The new entry.</param>
    /// <returns>The changed settings.</returns>
    public LibrarySettings With(SidecarFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var others = sidecarFolders.Where(other => other.FolderId != folder.FolderId);
        return this with { SidecarFolders = folder == new SidecarFolder(folder.FolderId) ? [.. others] : [.. others, folder] };
    }
}
