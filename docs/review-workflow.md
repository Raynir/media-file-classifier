# Review workflow (E08)

How review state, the review queue and re-analysis fit together. Decisions: D020, D021, D079.

## Review state (E08-S01-T01)

- `MediaItem.ReviewStatus` is `Unreviewed` or `Reviewed`. A reviewed item has a `ReviewOutcome`: `Accepted`, `Edited` or `Rejected`. An unreviewed item has none; the constructor enforces it.
- `MarkReviewed(outcome, now)` works from either state. `MarkUnreviewed(now)` clears the outcome.
- `ReviewStatusChangedAt` is the review date. It changes only when the status or the outcome changes (D079), so re-applying the same outcome keeps the date.
- New items start Unreviewed. Schema 23 added `review_outcome`; items reviewed before it count as Accepted.
- **Writing review state:** only `IMediaItemRepository.SetReviewAsync(ids, outcome or null, now)` (review actions, MFC-148) and the re-analysis reset write it, each as a targeted update. `UpdateAsync`, `UpdateRangeAsync` and the scan, rescan and watcher writes leave the review columns alone, so a stage holding a stale item can't undo a review or a reset.

## Review queue (E08-S01-T02)

`IOpenLibrary.ReviewQueue` (`IReviewQueue`, in `Infrastructure.Abstractions.Review`).

- **Membership:** `Indexed`, `Unreviewed`, and with AI results: at least one active, completed, unrejected analysis run (`AnalysisRun.ProvidesAiLayer`). Items without AI results are never queued (user choice, MFC-635).
- **Scope** (`ReviewQueueScope`): `Library`, `Folder(folderId, subfolder)` (case-insensitive, like the browser, D310), `Items(ids)` (search results or selection; any number, passed as one JSON parameter), `WithSuggestions` (a flagged user value or a tag suggestion). A collection scope comes with E11-S02.
- **Order** (`ReviewQueueOrder`): `NewestImportFirst` (default) or `OldestImportFirst`, by `imported_at` then item ID. `LowestConfidenceFirst` (E08-S05-T03) orders by the item's lowest AI confidence, ascending, among the AI field values and AI tags of its active, completed, unrejected runs, leaving out a field the user has set and a tag the user rejected; items with no scored value come last, ties go to the newest import. The score is stored in `media_item.lowest_confidence` (schema 24, 2 = no score), rewritten by every metadata write and left alone by whole-item writes, and `ix_media_item_review_confidence` gives the order, so the next item takes under 1 ms at 100,000 items. `IReviewQueue.HasConfidenceAsync` says whether any queued item has a score, so the page shows the option only then (D638).
- **Paging:** keyset. `GetNextAsync(scope, order, after)` returns the next `ReviewQueuePosition`; pass it back as `after` for the one after it (Skip, D021). The position stays valid after its item leaves the queue. `null` means nothing follows; start over with `after: null` to wrap around. `GetPageAsync` returns up to 1000 positions.
- **Progress:** `GetProgressAsync(scope)` returns `Reviewed` (indexed and reviewed) and `Pending` (queued); `Total` is their sum.
- **Index:** `ix_media_item_review_queue` on (`review_status`, `status`, `imported_at`, `id`).
- **Speed** (`ReviewQueueBenchmarkTests`, 100,000 items, 50,000 queued, desktop dev machine): the next item takes 0.2–0.9 ms in every scope; progress for the whole library takes about 70 ms.

## Pending review entry and Review page (E08-S01-T04, T05)

- **Entry:** `LibraryNavigation` has the Pending review entry (`GetReviewProgressQuery` for the whole library, count hidden at 0). It opens `ReviewPageViewModel` through `BrowserPages.ShowReview`, like Duplicates. `PendingReviewCount` keeps the last count for the Library menu command `library.review-pending` (Ctrl+Alt+R; Ctrl+Shift+R is Reveal in the browser).
- **Live counts:** the nav panel and the page refresh on `IMediaItemRepository.Changed` and on `IAnalyzerStateRepository.Changed`, which `ApplyRunAsync` raises, at most once a second. Applying a run doesn't change any media item row, so the second event is needed for the count to follow analysis. It is raised only when the run changed the effective values. Rejecting an active run also takes an item out of the queue, so `ReviewAsync` raises `IMediaItemRepository.Changed` when it writes metadata, even if the review state was already set.
- **Page:** progress, Scope (whole library, indexed folders) and Order (newest, oldest) and the empty states. Not built yet: the tiles and single mode (E08-S02, E08-S04), the other scopes and the scope chip, Lowest confidence order (MFC-674), the re-analysis notice, narrow-window layout and saving the order per library.
- **Outside the queue:** the `review` filter (`ReviewStateFilter`, multi-select over status and outcome, D625); `MediaItemSummary.AwaitsReview` (same rule as the queue) drives the Unreviewed dot in `TileBadge`, last in the badge row; `ItemDetails` carries the review state for the Details > Technical Review row.

## Re-analysis sends items back (E08-S01-T03)

- `IAnalyzerStateRepository.ApplyRunAsync` is where every new run becomes active (E06-S07-T03). When `ItemMetadata.ApplyRun` reports `EffectiveValuesChanged`, a reviewed item goes back to Unreviewed with no outcome, in the same transaction as the run.
- Only the review columns are written (`ExecuteUpdate`), so a concurrent favourite or file change is kept. The change time is the later of the run's completion and now, so it is never older than a review made meanwhile (D076). An item that is already unreviewed keeps its time (D079).
- A run that changes nothing effective (same values, or only user-owned fields, which become suggestions, D020) keeps the review. The first run of a reviewed item counts as a change.

## Review actions (E08-S03-T01, T02)

D021. Accept and Reject go through `ReviewItemsCommand` (`UseCases/Review/ReviewItems`); Edit is the editor's `EditMetadataCommand` with `Review: ReviewOutcome.Edited`; Skip writes nothing.

- **One transaction:** an `EditMetadataCommand` with a `Review` outcome writes through `IMediaItemRepository.ReviewAsync`, which applies the metadata change, rewrites the keyword index row and sets the review columns in one writer transaction per batch of 100 (a third targeted review writer next to `SetReviewAsync` and the re-analysis reset, D621). Every existing item with an active, completed AI run (`ItemMetadata.HasActiveAiRun`, rejected or not) gets the outcome, also when the edits change nothing; items without one are never queued (D620) and are skipped. `EditMetadataResult.ReviewedItemIds` names the items reviewed. Review actions don't write the bulk-edit activity event; their Review events come with undo (T04). Progress is reported for the items reviewed only; an item that already has it keeps its review date (D079). Without `Review`, edits (Details editor, bulk edits) leave the review state alone.
- **Accept** (`MetadataEdit.AcceptAiResults`, `ItemMetadata.AcceptAll`): every effective AI field value and tag becomes a user value with origin Accepted, referencing the active run it came from. Values the user already owns stay. On a rejected item, Accept first takes back the rejection of its active runs (`AnalysisRun.Unreject`), then confirms their values. A later re-analysis that differs flags a suggestion on them instead of replacing them (D020); it sends the item back to review only if the effective values change, e.g. a new AI tag the user doesn't own.
- **Edit:** only the fields and tags the user changed become user-owned (origin Edited); untouched AI values stay AI values, so a re-analysis still updates them.
- **Reject** (`MetadataEdit.RejectAiResults`, `ItemMetadata.RejectActiveRuns`): the active run of every analyzer that provides the AI layer is marked rejected (`analysis_run.rejected_at`, in the schema since the start), and its suggestions are cleared. Its AI text and tags stop being effective: the keyword index row is rebuilt from the effective values, so the item isn't found by them, and the tag filter (`EffectiveTagSql`) and the review queue skip rejected runs. User values, tag tombstones and the embedding stay, so semantic search still finds the item. The rejected run is kept; the next re-analysis makes a new active run, the rejected one becomes the previous run, and the item goes back to Unreviewed.

## Single review (E08-S02)

D627 to D629. **Start reviewing** on the Review page (`ReviewPageViewModel.StartRequested`) makes `BrowserPages.ShowSingleReview` put `SingleReviewViewModel` in the browser region and set `ShellRegions.IsFullWindow`, which hides navigation, toolbar and details (menu bar and status bar stay). Leaving (Esc, G, the Grid button, the close button) asks about staged edits first (`UnsavedChangesGuard`), then `CloseSingleReview` brings the Review page back. Any other page command leaves Single review first through `LeaveRunComparison`.

- **Walk:** `history` holds the items walked and `cursor` the shown one, so `←` goes back and forward again without reading the queue. Items come from `GetReviewQueuePageQuery` (positions after a cursor, `Limit` 4 at the start, then 3 ahead after each step). Accept and Reject send `ReviewItemsCommand`; Edit shows the editor with `SaveReview = ReviewOutcome.Edited`, and its `Saved` event advances; Skip leaves the item Unreviewed in the queue. The end screen offers Review skipped items, which restarts from the top (skipped items are still unreviewed, so they come again). An item removed meanwhile (details come back null) is dropped from the walk.
- **Pane:** `MetadataEditorView` with `IsReadOnlyMode` (inert controls through styles, because their visibility is bound); Edit swaps to editing.
- **Preloading (T04):** `PrepareWindow` holds the previous item, the shown one and the next `PreparedAhead` (3) as `Slot`s: the details query and the large thumbnail. A slot is cancelled and its thumbnail released when it leaves the window. The screen-sized image is decoded for the shown item only; the thumbnail shows at once. `LastStepMilliseconds` is the time of the last step until details and editor were shown. Measured on a real SQLite library, a step to a preloaded item takes about 3 ms (max under 10 ms), against the 100 ms target.
- **Shortcuts:** `SingleReviewCommands` registers the commands in scope `review` (A, E, S, →, X, ←, Esc, G, Ctrl+Enter, Z, Space) with the shortcut system, so they are rebindable and apply only while Single review is open and the action fits.
- **Not built yet:** Re-analyze and Undo (disabled with a tooltip until MFC-148 part B), the keyframe strip under videos, the Compare link on suggestion strips, the "This item changed" notice, narrow-window icon buttons, the collapse-preview toggle, starting at a given item (E08-S04).
