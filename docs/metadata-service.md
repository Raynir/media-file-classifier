# Metadata service (E07-S01)

Every screen reads an item's descriptive metadata through the queries below and changes it through one command. The rules of precedence (user, then AI, then file; D020, D047) stay in the domain model (`ItemMetadata`, see `docs/domain-model.md`); the service only loads, applies and stores.

Code: `src/MediaFileClassifier.UseCases/Metadata`.

## Reading

| Query | Returns |
|-------|---------|
| `GetItemMetadataQuery(itemId)` | `ItemMetadataView` of one item |
| `GetItemsMetadataQuery(itemIds)` | One view per distinct item, in the order given, loaded with one query per table |

An `ItemMetadataView` lists every descriptive field, empty ones too (`view[field]`). A `FieldMetadataView` holds the effective value and each layer: the user value (origin Edited or Accepted, the run it was accepted from), the latest AI value (run, model, confidence) even when a user value wins, the file's value, and the flagged new AI suggestion. The view also holds the effective tags, each with its source and suggestion kind (Added or Removed), and the tombstones (rejected tags). It reuses the domain records, so no mapping code is needed. A rich item (two analyzers with two runs each, every field, 80 AI tags) loads in about 2 ms.

## Writing

`EditMetadataCommand(ItemIds, Edits)` applies a list of `MetadataEdit`s, in order, to every item:

| Edit | Effect |
|------|--------|
| `SetField(field, value)` | A user value with origin Edited; clears its suggestion. An empty value hides the AI value. |
| `RevertField(field)` | Removes the user value; the AI or file value is effective again. |
| `ConfirmField(field)` | Copies the effective AI value into the user layer as Accepted, with its other-language form. |
| `AcceptFieldSuggestion(field)` | Replaces the user value with the new AI suggestion, as Accepted. |
| `DismissFieldSuggestion(field)` | Keeps the user value and clears the flag. |
| `AddTag(text)` | Adds a user tag as typed (cleaned, see below) and removes its tombstone. |
| `RemoveTag(tag)` | Removes the user tag with no tombstone; an AI or file tag of the same name shows again. |
| `RejectTag(tag)` | Removes the user tag and keeps a tombstone, so runs and the file don't add it again. Only items that show the tag get the tombstone, so a bulk reject doesn't block it on selected items that never had it. |
| `ConfirmTag(tag)` | Copies an effective AI tag into the user layer as Accepted. |
| `AcceptTagSuggestion(tag)` / `DismissTagSuggestion(tag)` | Follow or clear a tag's new AI suggestion. |

An edit that doesn't apply to an item (confirming a field with no AI value, removing a tag it doesn't have) leaves that item as it is, so one list works for a whole selection. A dismissed suggestion stays dismissed until a run gives a different result (a field's value differs from the user value and from the analyzer's previous run; an accepted tag the AI dropped is flagged again only if the previous run still gave it).

All the edits of one item are applied in one writer transaction together with its keyword index row, so the item is never half saved and the change is searchable on the next query. Many items are written in batches of 100 (`IItemMetadataRepository.UpdateManyAsync`), each batch its own short write so other writes get their turn (D072). Items that don't exist are skipped, and items an edit didn't change aren't rewritten. If a batch fails or is cancelled, the batches before it stay written.

The result is `EditMetadataResult(ChangedItemIds, Error)`.

## Notification

A command publishes one `ItemsMetadataChanged` with every changed item, `Change` flags (`Favorite`, `Fields`, `Tags`) and the changed fields, also when a later batch fails (the batches already written are published). The fields and tags named are those that really changed on at least one written item, not every edit in the list. A command that changes nothing publishes nothing. If a handler throws while the change is published after a failed write, the write's own error is the one that reaches the caller. `Ui/Browser/MetadataChangeHandler` refreshes the grid and reloads the details panel when its item is among them.

## Validation (E07-S01-T04)

`MetadataValidator` checks the edits before anything is written. The first problem is returned as `EditMetadataResult.Error`, a `MetadataValidationError` with a code, the field or tag, and the limit; nothing is written and nothing is published. The UI turns the code into a message. The limits are constants in `MetadataLimits`:

| What | Limit |
|------|-------|
| Title | 200 characters |
| Description, summary, notes | 10,000 characters |
| OCR text, transcript | 100,000 characters |
| List field (objects, scenes, actions, emotions, people) | 100 entries of up to 100 characters |
| Tag | 100 characters |
| User tags of one item | 200 |

A text value for a list field, or a list for a text field, is refused too. AI values and values read from files are not limited here.

A tag the user types is cleaned with `TagNormalizer.CleanUserTag`: punctuation around it, underscores and extra white space are handled as for AI tags, and nothing else changes: the case, the word form, synonyms and generic words stay as typed (D047). A tag is refused when it is empty after cleaning, holds a control character, a comma or a semicolon, or is too long.

The 200-tag limit depends on what an item already has, so when the edits add tags (`AddTag`, `ConfirmTag`, `AcceptTagSuggestion`) the command first tries them on the loaded metadata, without storing it. If any item would pass 200 user tags, the whole command is refused and no batch is written. An item that already has more than 200 isn't blocked from edits that add no tag. The check is a read before the writes, so a concurrent write in between could leave an item at 201, and `AddTagAsync` and `AcceptAll` don't check the limit; this is accepted for a single-user app.

## Tag autocomplete

The metadata editor's tag input (E07-S02-T02) asks `SuggestTagsQuery(Prefix, Limit)` for tags as the user types. The handler wraps `GetEffectiveTagsAsync`, so the tags match by either language form (D382) and come most used first, with their item counts, and the editor leaves out the tags the item shows already. There is no schema change.

## Unsaved changes and concurrent changes (E07-S12)

Staged editors register with `UnsavedChangesGuard` (`IStagedEditor`: `HasUnsavedChanges`, `Description`, `SaveAsync`, `Discard`). Anything that leaves the edited item calls `ConfirmLeaveAsync()` first: `SelectionModel.ConfirmChange` for selection gestures, the details panel for collapsing or hiding it, `LibraryOpener` for switching library and `QuitGuard` for closing the window. It shows Save / Discard / Stay for each editor with changes, and answers false on Stay or a failed save. Bulk editing (E07-S03) registers its own `IStagedEditor`.

If the selection moves without a gesture while changes are staged (a filter removes the item), the details panel keeps the item (`IsPinned`) until the changes are saved or dropped.

When `ItemsMetadataChanged` arrives for the shown item and the editor has staged changes, `MetadataEditorViewModel.MergeChangesAsync` refreshes the fields and tags with nothing staged and keeps the staged ones. If a staged field is among the changed `Fields`, or a staged tag change no longer fits the stored tags, the Save bar names them in a notice. It does nothing while a save runs, because the save reloads the editor itself.

## Provenance and AI-value actions (E07-S11)

`GetItemMetadataQuery` adds `ModelNames` (registration to name and version) so the editor can say which model wrote a value. A field's mark comes from its effective value: AI, a user value with origin Edited, or one with origin Accepted; a value read from the file has none. A user value with a new AI suggestion also gets the New suggestion mark. The marks are `Border.Provenance` styles (icon and word, so colour is never the only cue). Per field the editor stages Confirm AI value (`ConfirmField`), Use the AI or file value (`RevertField`), Accept suggestion (`AcceptFieldSuggestion`) and Dismiss (`DismissFieldSuggestion`); typing replaces a staged confirm, accept or dismiss, and Undo or Cancel drops it. A tag chip with a suggestion stages `AcceptTagSuggestion` or `DismissTagSuggestion`, unless a removal or rejection is staged on it. A field the describer can't produce (`GetDescriberFieldsQuery`) and that has no value shows "Not available with the current model".

## Bulk editing and undo (E07-S03)

With several items selected the details panel shows the bulk editor. `GetBulkMetadataQuery` reads what the selection shares (500 items in about 27 ms). Title, description, summary and notes can be set or cleared on every item; tags can be added, removed (user tags only) or rejected, never replaced. A field the user doesn't touch is left alone.

Save sends one `EditMetadataCommand` for the whole selection, so the writes, the 200-tag check and the single `ItemsMetadataChanged` work as described above. More than 20 items ask for a confirmation in the Save bar first. More than 500 items show progress (`EditMetadataCommand.Progress`, reported after each item and shown once per batch) and a Stop button; stopping keeps the batches already written. Tagging 10,000 items takes about 6 s in 100 batches and keeps the UI thread free; the undo of that takes about 2 s.

Undo is kept in memory for the session only (D038). With `CaptureUndo`, the handler takes `ItemMetadata.CaptureUserLayer()` (the user's field values, user tags, tombstones and tag suggestions) of each item before applying the edits and keeps those of the items that changed in `BulkUndoStore`, replacing the previous operation. `UndoBulkEditCommand` writes them back with `RestoreUserLayer` through `UpdateManyAsync` and publishes one change; items edited in between are overwritten. The store is emptied after an undo and when another library is opened. The undo is offered in the bar under the editor and as Edit, Undo (any time there is something to undo) and as `Ctrl+Z` while several items are selected (not in text fields).

## Edit history and undo of an operation (E07-S07)

Every write of descriptive metadata is logged in the transaction that writes it, so a cancelled or failed write leaves neither the value nor its log entry. `ItemMetadataRepository` compares what the item showed before and after (`MetadataSnapshot`) and stores one change per field or tag whose visible value or source changed (D1165). A cancelled bulk write keeps the batches already written, with their entries. The tables are described in [library-storage.md](library-storage.md).

**A new write path** passes a `MetadataOperation` to the repository; the compiler asks for it. All writes with the same operation `Id` share one entry, whose item count grows with each batch.

- `Kind` says what the operation is. Kinds for tag management (`TagRename`, `TagMerge`, `TagDelete`) and custom fields (`CustomFieldChange`, `CustomFieldDelete`, `CustomFieldChoiceDelete`) exist already. The numbers are stored, so never renumber them.
- `Id` is new by default. An operation that can be stopped and continued must store its ID and use it again. An analysis derives its ID from job, analyzer and model.
- `JobId` is the job that ran it. `Detail` holds the names the title needs (`Name`, `NewName`) and `Data`, free text for what the undo of a rule or field definition needs.
- `KeepsTagLayers` is on for the three tag kinds. The log then keeps every stored row of a changed tag, also of the AI's and the file's layer, and the undo puts each row back in its layer. A tag of an AI run that was replaced since moves to the newer run, if that run holds the tag the operation gave in its place. `ItemMetadata.CaptureTagLayers` and `RestoreTagLayers` are the domain side.

An item's first analysis, and an import into an item that showed nothing before, are one line without values (`MetadataKey.FirstValues`).

A change's new value isn't stored, only a fingerprint: the new value is the old value of the next change of the same item and key, or the current one if there is none. So a write that isn't logged would make the history wrong. `MetadataWritePathTests` fails when code outside the two logging methods writes the metadata tables, and `LibraryTestBed` checks each test's library for values that differ from what their last change left. AI and file values of an item whose first analysis is one line, and everything that came with a first import, can't be checked that way.

**Undo:** `UndoMetadataOperationCommand(OperationId, Progress)` undoes one logged operation, also after a restart. `IMetadataHistoryRepository.PreviewUndoAsync` gives the counts beforehand without changing anything, and `GetOperationsAsync` lists entries by kind, newest first.

- A value that changed since stays as it is and is counted in `MetadataUndoCounts` (D1172). For an operation with `KeepsTagLayers` an item is undone whole or skipped whole, so a merge never comes back by half.
- The undo is an operation of its own (`Undoes` names the undone one), written in batches of 100 items. A stopped undo goes on under the same entry when it's called again. `UndoneAt` is set with the last batch, and undoing twice does nothing. An operation that goes on after its undo can be undone again for what it changed since. `Undo` entries can't be undone.
- Values behind a line without values can't be put back; the item counts as skipped. If every value was skipped, the operation isn't marked as undone.
- Undo restores items only. Rules, tag definitions and field definitions are up to the feature's own command, which calls this for the items.
- Bulk edits keep their session undo (D415), logged as an `Undo` entry.

**History of an item:** `GetItemHistoryQuery(ItemId, Before, Limit)` gives a page of entries, newest first, one per operation; pass the page's `Next` as `Before` for the next one. An entry has the operation, the time, the model of an analysis, and its values before and after. A null `Before` or `After` means that the history can't tell. `Restore` says for each value whether it can be restored, and why not.

**Restore:** `RestoreFromHistoryCommand(ItemId, OperationId, Target)` puts back what the item had before the entry: one value, its tags or everything. `PreviewHistoryRestoreQuery` shows the result first. The restore is an operation of its own and can be undone like any other.

- A value that came from the AI or the file follows it again.
- For a tag operation across the library, the item's original tag rows come back in their layers. If the AI run is gone, its tag becomes the user's.
- A restore may go past the limit of 200 tags, as undo and import do.
- A RAW file that was paired with a picture meanwhile isn't restored, as the user wouldn't see it. `HistoryRestoreResult.HiddenBehind` names the picture, and the view loads again.
- Earlier values of a custom field that was deleted or has another type now are shown but not restored. The same goes for a deleted choice.

**Pruning:** `MetadataHistoryPruner` deletes entries older than the library's setting, one minute after the library opens and then daily. `SetHistoryRetentionCommand` and `ClearHistoryCommand` do it at once and return when the rows are gone. `CountPrunableHistoryQuery` counts the values they would delete, for the question before it. They send no notification.

- An operation is deleted only if no operation that stays started before it ended. A gap would lose values, because a change's new value is the old value of the next one. So an edit made during a long operation stays until that one is old too.
- Tag operations that run or wait stay, also when the history is cleared. Stopped and failed ones go when they are old. Tag rules always stay.
- Deleted custom fields and choices go with the operation that deleted them, so it can't be undone any more.
- An operation that goes on after it was pruned gets a new entry.

**Custom fields** use the key `MetadataKey.OfCustomField(id)` and are logged and undone like other values; see the next section.

An item removed from the library loses its history when its AI results are cleaned up; its user values stay.

## XMP sidecars (E07-S10)

`SidecarSynchronizer` (`UseCases/Sidecars`) keeps the sidecars up to date. It starts 3 seconds after the last change, at most 30 seconds after the first, and writes one file at a time.

- **Queue:** the edit history. `LibrarySettings.SidecarFolders` holds each folder's mode and the ID of the last history change its sidecars have, so waiting writes survive a restart or a disconnected drive. The history also names the removed tags and cleared fields (`SidecarContent`).
- **What the history doesn't name:** later analyzers of an item's first analysis log nothing. `ItemsMetadataChanged` names those items, and the stored position stays before the item's `first` line while its job is unfinished (`GetResumePositionAsync`).
- **All items** are written after turning sidecars on, and when history rows are missing after the stored position because the history was cleared or pruned. Change IDs are never reused, so a missing ID is a deleted row. Rows that pruning has only marked are still read.
- **Changes a sidecar missed:** when all items are written, and for items named by `SidecarsNeeded`, the item's history since the folder first got sidecars (`SidecarFolder.Since`, kept while they are off) names the tags and fields to take out (D1284). An ordinary edit takes out only what it changed.
- **Moved, returned and paired files:** `SidecarsNeeded` names items that need a sidecar at their place although no value changed. For a RAW file that loses its picture it also has the picture's tags and fields (`Foreign`). After a move outside the app the old sidecar stays (D1279). These requests are kept in memory only.
- **Skipped files:** a folder with read-only or failed files (`SidecarFolder.HasSkipped`) is checked in full once when the library is opened again (D1280). The mark is stored together with the position that leaves the files behind.
- **Turned off, or the folder is being removed:** a run stops before the next file, or before the next batch.
- **Merged folders:** the outer folder's progress is reset, so all its items are written again. An inner Off stays in force unless the outer folder has a choice of its own (D1285). A running pass notices the reset when it stores its position, and starts over.
- **Full disk:** the run of the folder stops at the first file, and its position stays (D1281).
- **Monitoring** ignores the sidecars and the temporary `.mfc-tmp` files, so a write starts no import job.
- **Pairs:** both files get the shown item's values.
- **Problems** are counted per run (`SidecarTally`), recorded as one `Sidecars` activity, and shown by `SidecarProblemNotifier` once per folder and problem. A run that only wrote one sidecar isn't recorded.

A new write path that logs to the history and raises `IItemMetadataRepository.Changed` needs nothing more.

### Importing sidecars (E07-S10-T05)

`SidecarImporter` takes the title, description and keywords of a new file's sidecar as user values. The media stage calls it after the thumbnails and before the item is stored as imported, so an interrupted import reads the sidecar again, and pairing and analysis already find the values.

- **When:** only at a file's first import, while it has no technical metadata yet, and if `LibrarySettings.ReadsSidecars` ("Read XMP sidecar files") is on. This switch is on by default and independent of writing (D1286). Files already in the library, changed photos and later changes of a sidecar are not read (D1288).
- **What:** texts fill only empty user fields (D1287). `ISidecarReader` reads `dc:title`, `dc:description` and `dc:subject` from `photo.jpg.xmp`, or else from `photo.xmp`, also when several files share that one.
- **Left out and logged:** keywords the tag editor refuses (over 100 characters, with a comma or semicolon) or beyond 200 tags, and texts over the limit. Shortened or split values would be written back beside the originals.
- **Spelling:** keywords keep theirs, apart from repeated spaces. A cleaned one would be added to the sidecar next to the original.
- **Tag rules** apply (D1178): a renamed or merged tag is imported under its new name, and a blocked one isn't. The sidecar keeps the old keyword (D1206).
- **`photo.jpg.png`** doesn't read `photo.jpg.xmp` while `photo.jpg` is there: that is the other file's sidecar.
- **Removed values don't come back:** the user's own tags and texts that the edit history names, and rejected tags, are skipped when the item no longer shows them. AI tags that a later analysis dropped don't count. Files with the same name count too (`ListSameNameItemsAsync`), because a RAW file and its JPEG become a pair only after the import. After the history was cleared, only rejections are known.
- **Pairs:** each file reads its own sidecar, and the pairing merges the values: all tags, and the picture's texts first.
- **History:** one `Import` line named after the sidecar (D1289, D1209). It has no job ID, because all values come in one write.
- **Written back:** the import is a logged edit, so with writing on the synchronizer looks at the sidecar once and finds it unchanged. A text without a default language, or with blanks around it, is put right once. The import isn't announced with `ItemsMetadataChanged`, because the browser would reload for every photo. If `photo.xmp` is shared, each file gets its own `photo.jpg.xmp` (D1203).
- **Unreadable sidecars** are logged and never fail the import. One that another program is writing is tried three times, 2 seconds apart.
- **Values this app wrote earlier**, AI ones included, come back as user values, because a sidecar doesn't say who wrote them.

## Custom fields (E07-S06)

The user defines own fields of five types: Text, Number (up to 15 digits, with an optional unit), Date, Choice and Rating (1 to 5).

**Definitions:** the commands in `UseCases/CustomFields` create, update, reorder and delete fields and choices. `GetCustomFieldsQuery` reads them, with use counts and the deleted fields that can come back. They return `CustomFieldResult` with an error code, or the operation to undo, and publish `CustomFieldsChanged`. They are refused while an import runs.

- At most 50 fields and 200 choices per field can be added by hand (`CustomFieldLimits`). An import or an undo may go past that.
- A change that rewrites values (deleting a field or choice, changing a type) is **one write transaction** with progress (DNEW-480): cancelling or a failure puts everything back, and other writes wait meanwhile. Measured on the developer machine (Release, 100,000 items with a value each, `CustomFieldPerformanceTests`): 12 to 17 s for a rating to a number, 13 to 19 s for renaming all choices, and 19 to 31 s for text to choice, deleting the field and undoing either. That is on a fast core. The work runs on one thread, and on a CPU with fast and slow cores (Intel 12th generation and later) Windows may run it on a slow one, where the same steps take 28 to 70 s (MFC-1237). The test pins itself to the fast cores (`FastCores`).
- A type changes only when every value fits (D1183); `CheckCustomFieldTypeQuery` names the items that don't. Values of hidden and removed items don't block it: they are cleared, and the undo brings them back. Choices that only their values need are made too, past the limit of 200 if necessary (DNEW-496).
- `UndoCustomFieldOperationCommand` restores the definition first, then the values that weren't changed since. A name that is taken meanwhile becomes "{name} (restored)". A value set since a type change on an item that is now hidden or removed is cleared when it does not fit the old type, and counted in `SkippedItems` (DNEW-494).
- A type change of a choice field that no item uses is logged without items, so its list can be brought back (DNEW-492). The history lists it with 0 items.
- A change of the values, or its undo, drops the bulk edit that `UndoBulkEditCommand` could still take back: that would restore the whole user layer, old custom values included (DNEW-497). The bulk edit stays undoable from the history.

**Values:** `MetadataEdit.SetCustomField` and `SetCustomChoice` go through `EditMetadataCommand`, so single edits, bulk edits, RAW and JPEG pairs and undo work as for other fields. `ItemMetadata.CustomValues` has an item's values, `BulkMetadataView.CustomFields` the shared and mixed ones. `ItemsMetadataChanged` has the flag `CustomFields`; an empty set of fields means any.

- When duplicates merge, the kept file's value wins and empty fields are filled from the others.
- `CustomFieldFormat` reads and shows values in the user's culture, or in the neutral format for files.
- Filters: [search-index.md](search-index.md), "Custom field filters". `GetCustomFieldSearchesQuery` names the saved searches that use a field, for the question before it is deleted.
- Export and import: [library-package-format.md](library-package-format.md).
