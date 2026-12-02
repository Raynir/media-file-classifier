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
- **Live counts:** the nav panel and the page refresh on `IMediaItemRepository.Changed` and on `IAnalyzerStateRepository.Changed`, which `ApplyRunAsync` raises, at most once a second. Applying a run doesn't change any media item row, so the second event is needed for the count to follow analysis. It is raised only when the run changed the effective values. Rejecting an active run also takes an item out of the queue, so the review actions (MFC-148) that do it must raise a change too.
- **Page:** progress, Scope (whole library, indexed folders) and Order (newest, oldest) and the empty states. Not built yet: the tiles and single mode (E08-S02, E08-S04), the other scopes and the scope chip, Lowest confidence order (MFC-674), the re-analysis notice, narrow-window layout and saving the order per library.
- **Outside the queue:** the `review` filter (`ReviewStateFilter`, multi-select over status and outcome, D625); `MediaItemSummary.AwaitsReview` (same rule as the queue) drives the Unreviewed dot in `TileBadge`, last in the badge row; `ItemDetails` carries the review state for the Details > Technical Review row.

## Re-analysis sends items back (E08-S01-T03)

- `IAnalyzerStateRepository.ApplyRunAsync` is where every new run becomes active (E06-S07-T03). When `ItemMetadata.ApplyRun` reports `EffectiveValuesChanged`, a reviewed item goes back to Unreviewed with no outcome, in the same transaction as the run.
- Only the review columns are written (`ExecuteUpdate`), so a concurrent favourite or file change is kept. The change time is the later of the run's completion and now, so it is never older than a review made meanwhile (D076). An item that is already unreviewed keeps its time (D079).
- A run that changes nothing effective (same values, or only user-owned fields, which become suggestions, D020) keeps the review. The first run of a reviewed item counts as a change.
