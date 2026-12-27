# Duplicate review and comparison (E12-S03)

The Duplicates view lists the open duplicate groups and compares the members of the selected one. It opens from the **Duplicates** entry of the navigation panel's Library section and takes the media browser's place in the main content area. Resolving, ignoring and the History tab come with MFC-144 part B.

## Opening it

`NavigationEntry` has an optional `Open` action instead of a `BrowseScope`. The Duplicates entry (`LibraryNavigation.DuplicatesKey`) is always shown; its count is the number of open groups from `GetDuplicateStatisticsQuery`, hidden while it is 0, and it follows the groups through `IDuplicateGroupRepository.Changed` (at most one refresh a second, like the other counts).

`BrowserPages` swaps `ShellRegions.Browser`: `ShowDuplicates()` remembers the browser (grid) and shows `DuplicatesViewModel`; `ShowBrowser()` puts the grid back. Picking any scope entry calls `ShowBrowser()`, and so does a library change (`LibraryShell.Update`). The browser keeps its scope, search and selection while the page is open. The smoke script step `nav <key>` picks an entry as a click does.

## The list

`GetDuplicateGroupsQuery(sort, filter)` returns `DuplicateGroupList` with the open groups from `IDuplicateGroupRepository.GetSummariesAsync` and the totals for the header (all open groups, whatever the filter). Sort: wasted space (default, largest first), type, group size. Filter: All, Exact, Similar; Similar is every type that is not Exact, so MFC-142's Visual groups appear there. Wasted space is the summed size of the members minus the largest one. A row shows a strip of up to four small thumbnails of its first members; it loads them when the row is realised (`DuplicateComparisonViewModel.LoadStripAsync`) and lets go of them when the row scrolls out of view.

## The comparison

`GetDuplicateGroupQuery(groupId, keeperOrder)` returns `DuplicateGroupDetail`: the type, the members and the suggested keeper. A member has its name, format, size, resolution, date taken, folder, creation time and the user's metadata: the tags the user set, the descriptive fields the user edited, the filled custom fields (counted as edits) and the favorite mark. Collections have no repository yet, so they are not counted. A member is not available (greyed, never the keeper) when it is Missing or Excluded, or its folder is offline.

`DuplicateComparisonViewModel` makes one card per member. Each card has the same attribute rows in the same order; a row whose value differs between members is tinted. The suggested keeper starts selected with a "Suggested" badge and the rule that picked it; the user can pick another available member. With more than four members the cards scroll sideways.

Keyboard (physical keys, D049): Up and Down change the group, Left and Right move between cards, Space sets the keeper, Z toggles zoom compare, Esc leaves it. Tab goes through the list, the buttons and the cards' radio buttons.

## Keeper rules

`KeeperSuggester.Suggest(members, order)` applies the rules in order; each keeps only the members that rank best by it, and the first rule that leaves one member decides. The rules: most user metadata, highest resolution, largest file, original format (a fixed ranking: raw, HEIC, JPEG, TIFF, lossless exports, then web formats such as WebP and AVIF) and oldest (file creation date). Unavailable members are never suggested; if every rule ties, the first member is taken.

The order is per library and lives in `settings.json` under `duplicates.keeperRules.<library ID>` as a JSON array of rule names (`KeeperRuleSettings`); the default order removes the key, and a saved order that lacks a rule gets the missing rules appended. A library moved to another machine uses the default order. The "Keeper rules" popover moves a rule up or down, resets to the default, and re-runs the suggestion.

## Resolving a group (E12-S04)

The **Resolve group...** button (Enter) opens a dialog for the selected group; **Not duplicates** (I) ignores it. Every action is written to the resolution log, which the History view lists.

- **Keeper:** the suggested member is pre-picked; **Change...** lists the members. An offline, Missing or Excluded member can't be the keeper.
- **Merge metadata** (on by default): the keeper takes the members' user metadata (`MetadataMerge`, see MFC-839). A value that differs from the keeper's is a conflict; the expander shows a radio per value, with the keeper's value picked. Only a value some member has can be picked.
- **Remove from library** (on by default): the other members become Excluded, so rescans leave them alone (`docs/rescan.md`). With it off the group is marked Resolved and every member stays.
- **Move files to the trash** (off by default, needs removal): ticking it shows every path and turns the button into the danger button "Resolve and move N files to trash"; Enter never triggers it. Files go to the system trash only (D024), never deleted permanently. A member whose folder is offline or whose item is Missing is never handed to the trash. A file the trash refuses (no trash at its location, read-only, no full path) or fails on stays on disk and its item stays removed; a report dialog lists every file, the ones that stayed first, and appears only when a file stayed.
- **Plan:** `DuplicateResolutionPlan` decides which members are removed and trashed. The keeper is never removed or trashed, a group has at least two members, and trash without removal is refused.
- **Order:** the merge is written first, then the log entry together with the group state (Open only: one resolution per group), then the items are excluded, then the files are trashed. The log entry exists before any file moves. If the log refuses (the group changed meanwhile), the merge is reverted.

### Undo and History

**History** (next to Open groups) lists resolutions newest first, 100 at a time with **Show more**: date, keeper, each member's action, and the trashed paths in an expander. **Undo** re-includes the removed members, reverts the merge and sets the group Open again if it still exists. A trashed file isn't on disk, so its item turns Missing and comes back when the file is restored from the Recycle Bin. The merge revert (`MetadataMergeRevert`) undoes only what the merge did, and only where the keeper still holds the merged value: added tags (tags the keeper had rejected are rejected again), copied or chosen fields, and the favorite. Later edits stay. An ignored group has **Mark as duplicates again**. The entry is marked undone first, in the same transaction as the group state, so it can't be undone twice. Entries are kept forever.

### Resolve all exact groups

The header button opens a dialog with every open Exact group's suggested keeper (the library's keeper rule order), the file count, the wasted space and a virtualised list of all paths, with the same remove and trash options. Conflicts keep the keeper's value (D594). Groups with no keepable member are left out, and groups that changed since the dialog opened are skipped. Each group gets its own log entry and can be undone on its own.

## Zoom compare

Only groups that are not Exact have it (exact copies look the same). The attribute rows give way to large previews. All previews bind to one `ZoomState` (scale and centre as fractions of the image), so the mouse wheel, dragging and the double-click reset act on every member at the same area, whatever their resolutions. `ZoomImage` is the control: it draws the part of its image that the state names.

## Tests

`GetDuplicateGroupQueryTests` (real library), `DuplicateGroupListTests`, `KeeperSuggesterTests`, `DuplicatesViewModelTests`, `DuplicateComparisonViewModelTests`, `ZoomStateTests`, `ZoomImageTests` and `NavigationPanelTests`. Resolution: `DuplicateResolutionPlanTests`, `MetadataMergeRevertTests`, `DuplicateResolutionFlowTests` (real library, fake trash), `DuplicateResolutionRepositoryTests`, `ResolveGroupDialogTests`, `BulkResolveDialogTests`, `DuplicateHistoryViewModelTests`. The real-app script is `tools/ui-smoke/duplicates.smoke`.
