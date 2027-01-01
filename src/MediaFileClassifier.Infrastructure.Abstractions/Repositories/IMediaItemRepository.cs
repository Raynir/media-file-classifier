using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;

namespace MediaFileClassifier.Infrastructure.Abstractions.Repositories;

/// <summary>
/// Stores the media items of an open library.
/// </summary>
public interface IMediaItemRepository
{
    /// <summary>
    /// Raised after items were added, changed or deleted, e.g. so the media browser reloads (E14-S01-T02). It's
    /// raised on the writing thread, once per write or batch.
    /// </summary>
    event EventHandler? Changed;

    /// <summary>
    /// Gets an item.
    /// </summary>
    /// <param name="id">Item ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The item, or <c>null</c> if there's none with the ID.</returns>
    Task<MediaItem?> GetAsync(Id<MediaItem> id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the item at a path in a folder.
    /// </summary>
    /// <param name="folderId">The folder.</param>
    /// <param name="path">Path relative to the folder.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The item, or <c>null</c> if there's none at the path.</returns>
    Task<MediaItem?> FindByPathAsync(Id<IndexedFolder> folderId, RelativePath path, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the path, size and modification time of every item in a folder, without loading the items, so discovery
    /// can skip unchanged files (E03-S02-T03).
    /// </summary>
    /// <param name="folderId">The folder.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The facts, in no particular order.</returns>
    Task<IReadOnlyList<MediaItemFileState>> GetFileStatesAsync(Id<IndexedFolder> folderId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the items with a full content hash, e.g. byte-identical copies (E01-S06, E12).
    /// </summary>
    /// <param name="contentHash">The content hash.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items, in ID order.</returns>
    Task<IReadOnlyList<MediaItem>> FindByContentHashAsync(UInt128 contentHash, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the items with a quick fingerprint and size, e.g. a moved or renamed file (E01-S06).
    /// </summary>
    /// <param name="fingerprint">The fingerprint.</param>
    /// <param name="sizeBytes">The file size in bytes; a fingerprint is only meaningful with it.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items, in ID order.</returns>
    Task<IReadOnlyList<MediaItem>> FindByFingerprintAsync(UInt128 fingerprint, long sizeBytes, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the identity facts of every item, for file matching to compare in memory (E01-S06-T05).
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The facts, in ID order.</returns>
    Task<IReadOnlyList<MediaItemIdentity>> GetIdentitiesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets items whose full content hash isn't computed yet, for the background hashing job (E01-S06-T02).
    /// </summary>
    /// <param name="limit">Maximum number of items to return.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items, in ID order.</returns>
    Task<IReadOnlyList<MediaItem>> GetWithoutContentHashAsync(int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the items with a status, e.g. the ones an import still has to process, or the failed ones to retry (E03-S07).
    /// </summary>
    /// <param name="status">Status to look for.</param>
    /// <param name="folderId">Folder to look in, or <c>null</c> for the whole library.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items, in ID order.</returns>
    Task<IReadOnlyList<MediaItem>> GetByStatusAsync(MediaItemStatus status, Id<IndexedFolder>? folderId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets every item of a folder, whatever its status, e.g. to apply changed folder rules (E02-S03-T03).
    /// </summary>
    /// <param name="folderId">The folder.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items, in ID order.</returns>
    Task<IReadOnlyList<MediaItem>> GetByFolderAsync(Id<IndexedFolder> folderId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the items under a path of a folder, whatever their status, e.g. for a deleted path that may have been a
    /// folder (MFC-1054). Folder names ignore case, as in the browser (D310).
    /// </summary>
    /// <param name="folderId">The folder.</param>
    /// <param name="path">The path; the items whose path starts with it and a <c>/</c> are returned.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items, in ID order.</returns>
    Task<IReadOnlyList<MediaItem>> GetUnderAsync(Id<IndexedFolder> folderId, RelativePath path, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the items of each folder by status (E02-S03-T06). Folders without items aren't listed.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>One count per folder and status.</returns>
    Task<IReadOnlyList<FolderItemCount>> CountByFolderAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the items by media type and status, with their summed file sizes, in one aggregate query
    /// (E02-S05-T01). Combinations without items aren't listed.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>One count per media type and status.</returns>
    Task<IReadOnlyList<ItemStatisticsCount>> CountByTypeAndStatusAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the earliest and the latest date of the items before a day (MFC-868). The date is the Date filter's: the
    /// date taken, else the file date, in local time. Excluded items and the hidden files of pairs don't count.
    /// </summary>
    /// <param name="before">The local day that ends the range; items from its start on don't count.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The two local clock times, or <see langword="null"/> when there are no such items.</returns>
    Task<(DateTime First, DateTime Last)?> GetDateSpanAsync(DateTime before, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the items between local days, by the date of <see cref="GetDateSpanAsync"/>, in one aggregate query
    /// (MFC-868). Each count is the number of items the Date filter finds for the same range.
    /// </summary>
    /// <param name="bounds">The local days that separate the ranges, ascending, at least one.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// One count more than there are bounds: the items before the first bound, those from each bound to the next, and
    /// those from the last bound on.
    /// </returns>
    Task<IReadOnlyList<int>> CountByDateAsync(IReadOnlyList<DateTime> bounds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the exact duplicate candidates: groups of items that share a full content hash (E03-S07-T06). Duplicate
    /// review and resolution build on them (E12).
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The groups of two or more items, in content hash order, each with its items in ID order.</returns>
    Task<IReadOnlyList<ExactDuplicateGroup>> GetExactDuplicatesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets an item's technical metadata (E03-S03).
    /// </summary>
    /// <param name="itemId">Item ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The metadata, or <c>null</c> if it isn't extracted yet.</returns>
    Task<TechnicalMetadata?> GetTechnicalMetadataAsync(Id<MediaItem> itemId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds the imported items of one kind (Pending, Indexed or Error) whose stored technical metadata carries a
    /// matching warning, e.g. an FFmpeg-unavailable one (MFC-1157).
    /// </summary>
    /// <param name="mediaType">The kind of items to look at.</param>
    /// <param name="isWanted">Tells whether a warning matches.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The item IDs.</returns>
    Task<IReadOnlyList<Id<MediaItem>>> GetIdsWithWarningsAsync(MediaType mediaType, Func<ExtractionWarning, bool> isWanted, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces only an item's technical metadata, leaving the item row (status, review, favourite) alone (MFC-1157).
    /// Does nothing when the item is gone.
    /// </summary>
    /// <param name="metadata">The new metadata.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when it is written.</returns>
    Task ReplaceTechnicalMetadataAsync(TechnicalMetadata metadata, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a page of items in ID order, which follows creation time to the millisecond (UUIDv7).
    /// </summary>
    /// <param name="offset">Number of items to skip.</param>
    /// <param name="limit">Maximum number of items to return.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items.</returns>
    Task<IReadOnlyList<MediaItem>> GetPageAsync(int offset, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a page of tile summaries, newest first (E14-S01-T02). Newest means the latest ID, which follows the time
    /// the item was added (UUIDv7).
    /// </summary>
    /// <param name="offset">Number of items to skip.</param>
    /// <param name="limit">Maximum number of items to return.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The summaries.</returns>
    Task<IReadOnlyList<MediaItemSummary>> GetSummariesAsync(int offset, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the IDs of the items a filter shows, in the order of
    /// <see cref="GetSummariesAsync(MediaItemFilter, int, int, CancellationToken)"/>, without loading the items (E14-S03):
    /// for range selection and for resolving Select all.
    /// </summary>
    /// <param name="filter">The items to read, the same as for the counts and pages.</param>
    /// <param name="offset">Number of IDs to skip, counted from <paramref name="newest"/> when it's given.</param>
    /// <param name="limit">Maximum number of IDs to return.</param>
    /// <param name="newest">If given, only this item and older ones, so items added later are left out.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The IDs.</returns>
    Task<IReadOnlyList<Id<MediaItem>>> GetIdsAsync(MediaItemFilter filter, int offset, int limit, Id<MediaItem>? newest = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks or unmarks items as favorites (E11-S01), in batches of one transaction each and without loading the items,
    /// so other columns that changed meanwhile, such as the status, are not overwritten. Items that already have the
    /// value, or no longer exist, are left alone.
    /// </summary>
    /// <param name="ids">The item IDs.</param>
    /// <param name="isFavorite">The new value.</param>
    /// <param name="now">The change time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The IDs of the items that changed.</returns>
    Task<IReadOnlyList<Id<MediaItem>>> SetFavoriteAsync(IReadOnlyCollection<Id<MediaItem>> ids, bool isFavorite, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the review state of items (E08-S01, D021): reviewed with an outcome, or back to unreviewed. This is the only
    /// way review state is written after an item is added; <see cref="UpdateAsync(MediaItem, CancellationToken)"/> leaves
    /// it alone, so a stale item can't undo a review or a re-analysis reset. Batches of one transaction each, without
    /// loading the items. Items that already have the state (status and outcome), or no longer exist, are left alone,
    /// so their change time stays (D079).
    /// </summary>
    /// <param name="ids">The item IDs.</param>
    /// <param name="outcome">The review outcome, or <c>null</c> for unreviewed.</param>
    /// <param name="now">The change time, which becomes the review date.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The IDs of the items that changed.</returns>
    Task<IReadOnlyList<Id<MediaItem>>> SetReviewAsync(IReadOnlyCollection<Id<MediaItem>> ids, ReviewOutcome? outcome, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies a review action to items (E08-S03, D021): a change to each item's metadata and the review outcome, in one
    /// transaction per batch, so an item is never left with the action's metadata but not its review state, or the other
    /// way round. Like <see cref="SetReviewAsync"/> it writes only the review columns of the item row, and an item that
    /// already has the outcome keeps its change time (D079). The item's keyword index row is rewritten with its metadata.
    /// Items that no longer exist, and items without an active, completed AI run (<see cref="ItemMetadata.HasActiveAiRun"/>,
    /// never queued, D620), are skipped.
    /// </summary>
    /// <param name="ids">The item IDs.</param>
    /// <param name="operation">The operation the change belongs to, for the edit history.</param>
    /// <param name="change">Changes one item's metadata, on the writer's thread; returns whether it changed anything.</param>
    /// <param name="outcome">The review outcome every item gets.</param>
    /// <param name="now">The change time, which becomes the review date.</param>
    /// <param name="metadataWritten">Receives, after each batch is stored, the items whose metadata changed.</param>
    /// <param name="reviewedBefore">Receives, after each batch is stored, the items it reviewed with their review state
    /// before the action, for the action's undo (E08-S03-T04).</param>
    /// <param name="cancellationToken">Cancellation token. Batches already written stay written.</param>
    /// <returns>The IDs of the items reviewed: those that exist and have an active AI run.</returns>
    Task<IReadOnlyList<Id<MediaItem>>> ReviewAsync(
        IReadOnlyCollection<Id<MediaItem>> ids,
        MetadataOperation operation,
        Func<ItemMetadata, bool> change,
        ReviewOutcome outcome,
        DateTimeOffset now,
        Action<IReadOnlyList<Id<MediaItem>>>? metadataWritten = null,
        Action<IReadOnlyDictionary<Id<MediaItem>, ReviewState>>? reviewedBefore = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Undoes review actions (E08-S03-T04): a change to each item's metadata and its review columns set back to the given
    /// state, date included, in one transaction per batch (like <see cref="ReviewAsync"/>). The keyword index row is
    /// rewritten with the metadata. Items that no longer exist are skipped.
    /// </summary>
    /// <param name="states">Each item with the review state to put back.</param>
    /// <param name="operation">The operation the change belongs to, for the edit history.</param>
    /// <param name="change">Changes one item's metadata, on the writer's thread; returns whether it changed anything.</param>
    /// <param name="restored">Receives, after each batch is stored, the items it put back.</param>
    /// <param name="cancellationToken">Cancellation token. Batches already written stay written.</param>
    /// <returns>The IDs of the items put back.</returns>
    Task<IReadOnlyList<Id<MediaItem>>> RestoreReviewAsync(
        IReadOnlyDictionary<Id<MediaItem>, ReviewState> states,
        MetadataOperation operation,
        Func<ItemMetadata, bool> change,
        Action<IReadOnlyList<Id<MediaItem>>>? restored = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds which of the given items still exist (E14-S03), e.g. to keep a selection across a refresh.
    /// </summary>
    /// <param name="ids">The item IDs.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The IDs that exist.</returns>
    Task<IReadOnlySet<Id<MediaItem>>> GetExistingIdsAsync(IReadOnlyCollection<Id<MediaItem>> ids, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets where items are and their status, without loading them whole (E14-S04), e.g. to open, reveal or copy
    /// the paths of the selected items.
    /// </summary>
    /// <param name="ids">The item IDs.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The paths of the items that exist, in no particular order.</returns>
    Task<IReadOnlyList<MediaItemPath>> GetPathsAsync(IReadOnlyCollection<Id<MediaItem>> ids, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets items by ID, e.g. the selection to remove from the library or the excluded items to restore (E02-S10).
    /// </summary>
    /// <param name="ids">The item IDs.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items that exist, in no particular order.</returns>
    Task<IReadOnlyList<MediaItem>> GetByIdsAsync(IReadOnlyCollection<Id<MediaItem>> ids, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks items Excluded with a reason, e.g. when the user removes them from the library (E02-S10-T01, D024). Each
    /// batch of 100 is loaded and changed in one short write, so only the status columns change and nothing written
    /// meanwhile is lost. Items already Excluded keep their status and reason. Nothing else about the item changes.
    /// </summary>
    /// <param name="ids">The item IDs.</param>
    /// <param name="reason">The status reason.</param>
    /// <param name="now">The time of the change.</param>
    /// <param name="cancellationToken">Cancellation token. Batches already written stay written.</param>
    /// <returns>The IDs of the items that changed.</returns>
    Task<IReadOnlyList<Id<MediaItem>>> ExcludeAsync(IReadOnlyCollection<Id<MediaItem>> ids, string reason, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the items added after an item, which is its position in the newest-first order of
    /// <see cref="GetSummariesAsync(int, int, CancellationToken)"/>. It still works after the item was deleted.
    /// </summary>
    /// <param name="id">Item ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of newer items.</returns>
    Task<int> CountNewerAsync(Id<MediaItem> id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the items.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of items.</returns>
    Task<int> CountAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a page of tile summaries of the items a filter shows, newest first, as <see cref="GetSummariesAsync(int, int, CancellationToken)"/>.
    /// </summary>
    /// <param name="filter">Which items to show (E13-S02).</param>
    /// <param name="offset">Number of items to skip.</param>
    /// <param name="limit">Maximum number of items to return.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The summaries.</returns>
    Task<IReadOnlyList<MediaItemSummary>> GetSummariesAsync(MediaItemFilter filter, int offset, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the IDs of every item a filter shows, newest first, in one read: a snapshot of the filter at that moment,
    /// so items that change while a caller works through the list can't shift it (MFC-994).
    /// </summary>
    /// <param name="filter">Which items to show.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The IDs.</returns>
    Task<IReadOnlyList<Id<MediaItem>>> GetFilteredIdsAsync(MediaItemFilter filter, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the tile summaries of the given items, e.g. the hits of a search page (E09-S01). Items that no longer
    /// exist are left out.
    /// </summary>
    /// <param name="ids">The item IDs.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The summaries, in no particular order.</returns>
    Task<IReadOnlyList<MediaItemSummary>> GetSummariesByIdsAsync(IReadOnlyCollection<Id<MediaItem>> ids, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the items a filter shows that were added after an item: its position in
    /// <see cref="GetSummariesAsync(MediaItemFilter, int, int, CancellationToken)"/>.
    /// </summary>
    /// <param name="filter">Which items to show.</param>
    /// <param name="id">Item ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of newer items.</returns>
    Task<int> CountNewerAsync(MediaItemFilter filter, Id<MediaItem> id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the items a filter shows.
    /// </summary>
    /// <param name="filter">Which items to show.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of items.</returns>
    Task<int> CountAsync(MediaItemFilter filter, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the subfolders of a folder's subfolder that hold items, from the items' paths, with the number of items
    /// in each, the ones inside it included (E13-S02-T03). Excluded items don't count.
    /// </summary>
    /// <param name="folderId">The indexed folder.</param>
    /// <param name="subfolder">The subfolder whose subfolders to list, with <c>/</c> separators; empty for the folder itself.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The subfolders' names and item counts, by name.</returns>
    Task<IReadOnlyList<(string Name, int Count)>> GetSubfoldersAsync(Id<IndexedFolder> folderId, string subfolder, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds an item.
    /// </summary>
    /// <param name="item">The new item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the item is stored.</returns>
    Task AddAsync(MediaItem item, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds many items, e.g. during ingestion. They're written in batches, each its own short write, so other writes
    /// such as the user's edits get their turn between batches (D072).
    /// </summary>
    /// <param name="items">The new items.</param>
    /// <param name="cancellationToken">Cancellation token. Batches already written stay written.</param>
    /// <returns>A task that completes when every item is stored.</returns>
    Task AddRangeAsync(IReadOnlyCollection<MediaItem> items, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the changes made to an item, e.g. by <see cref="MediaItem.ChangeStatus"/>. The review state isn't written:
    /// use <see cref="SetReviewAsync"/>.
    /// </summary>
    /// <param name="item">The changed item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the changes are stored.</returns>
    Task UpdateAsync(MediaItem item, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the changes made to many items, in batches like <see cref="AddRangeAsync"/>. The review state isn't
    /// written: use <see cref="SetReviewAsync"/>.
    /// </summary>
    /// <param name="items">The changed items.</param>
    /// <param name="cancellationToken">Cancellation token. Batches already written stay written.</param>
    /// <returns>A task that completes when every change is stored.</returns>
    Task UpdateRangeAsync(IReadOnlyCollection<MediaItem> items, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores what a rescan or a watched change found out about items' files (MFC-1053): their location (moved with
    /// <see cref="MediaItem.Relocate"/>), file facts, hashes and status. The user's favourite and review mark are kept
    /// as stored, so an edit made while the items were being checked isn't lost. The status isn't written when the
    /// stored or the given item is Excluded, since only the user removes or restores an item; an item deleted meanwhile
    /// is skipped. An item may take a path that another of the items leaves, as when two files swap
    /// names: those items are written together in one transaction, the others in batches like
    /// <see cref="AddRangeAsync"/>.
    /// </summary>
    /// <param name="items">The changed items.</param>
    /// <param name="cancellationToken">Cancellation token. Batches already written stay written.</param>
    /// <returns>A task that completes when every change is stored.</returns>
    Task UpdateFilesAsync(IReadOnlyCollection<MediaItem> items, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the changes made to an item together with its technical metadata, in one transaction, replacing any
    /// metadata stored before. The user's favourite and review mark are kept as stored (MFC-1053), and an item deleted
    /// meanwhile is skipped.
    /// </summary>
    /// <param name="item">The changed item.</param>
    /// <param name="metadata">The item's technical metadata.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when both are stored.</returns>
    Task UpdateAsync(MediaItem item, TechnicalMetadata metadata, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes an item with everything that belongs to it: metadata, runs, tags, keyframes, embeddings and
    /// collection memberships. Thumbnails on disk are the caller's to delete.
    /// </summary>
    /// <param name="id">Item ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> if the item existed.</returns>
    Task<bool> DeleteAsync(Id<MediaItem> id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a duplicate item, as <see cref="DeleteAsync"/> does, and stores a Missing item moved to its file, in one
    /// write: a file moved between drives keeps its old item, and the copy's item goes (MFC-1052). Nothing is written
    /// unless the duplicate is still at the moved item's new path and the moved item is still Missing.
    /// </summary>
    /// <param name="moved">The moved item, already relocated to the duplicate's folder and path.</param>
    /// <param name="duplicateId">The duplicate item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> if both were written.</returns>
    Task<bool> ReplaceWithMovedAsync(MediaItem moved, Id<MediaItem> duplicateId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes up to <paramref name="limit"/> items of a folder, as <see cref="DeleteAsync"/> does, in one short write.
    /// Removing a folder calls it until nothing is left (E02-S03-T04).
    /// </summary>
    /// <param name="folderId">The folder.</param>
    /// <param name="limit">The most items to delete.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The deleted items, so the caller can delete their thumbnails; empty when the folder has none left.</returns>
    Task<IReadOnlyList<Id<MediaItem>>> DeleteFromFolderAsync(Id<IndexedFolder> folderId, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes up to <paramref name="limit"/> items whose status is Missing, as <see cref="DeleteAsync"/> does, in one
    /// short write. The status is checked in the same write, so an item that came back meanwhile stays (E02-S04-T04).
    /// </summary>
    /// <param name="limit">The most items to delete.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The deleted items, so the caller can delete their thumbnails; empty when none are left.</returns>
    Task<IReadOnlyList<Id<MediaItem>>> DeleteMissingAsync(int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes the given items whose status is Excluded with the given reason, as <see cref="DeleteAsync"/> does, in
    /// one short write per batch: "forgetting" items the user removed from the library (E02-S10-T04). The status is
    /// checked in the same write, so an item restored meanwhile stays.
    /// </summary>
    /// <param name="ids">The item IDs.</param>
    /// <param name="reason">The status reason the items must have.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The deleted items, so the caller can delete their thumbnails.</returns>
    Task<IReadOnlyList<Id<MediaItem>>> DeleteExcludedAsync(IReadOnlyCollection<Id<MediaItem>> ids, string reason, CancellationToken cancellationToken = default);
}
