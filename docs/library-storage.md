# Library storage

How a library is stored on disk (E01-S03). The code is in `src/MediaFileClassifier.Infrastructure.DataAccess`; the interfaces are in `Infrastructure.Abstractions/Libraries` and `Infrastructure.Abstractions/Repositories`.

## Folder layout

A library is one self-contained folder, so it can be backed up or moved as a unit (D003, D004).

```
<name>.mfc/
  library.db         SQLite database (D003)
  library.db-wal     write-ahead log, while the library is open
  library.db-shm     WAL index, while the library is open
  library.lock       held by the app instance that has the library open
  thumbnails/
    a7/              last two hex digits of the item ID
      019a3b2c-...-0000000000a7.webp
  backups/
    library-v1-20261030-120000-000.db   taken before a schema migration or a metadata import
    library-damaged-<time>.db           a damaged database, never deleted by the app
    library-replaced-<time>.db          what Undo import replaced, kept for 14 days
    before-restore-<time>/              what a restore or Undo restore replaced, kept for 14 days
      library.db, covers/, search-images/, restore.json
    restoring-<32 hex>/                 an unpacked backup, only while a restore runs
    restoring.json                      the journal, only while files are swapped
  imports/
    last.mfcpkg      copy of the last imported metadata package
```

- **Create:** `ILibraryStore.CreateAsync(parent, name)` creates the folder, the database at the latest schema, the library record and `thumbnails/`. It fails with `AlreadyExists` if a non-empty folder of that name exists. If creating fails or is cancelled after the lock is taken, it removes what it made, so the library can be created again.
- **Open:** `ILibraryStore.OpenAsync(folder)` takes the lock, migrates an older schema after a backup, and returns an `IOpenLibrary`. Disposing it waits for queued writes, closes every connection, which folds the WAL back into `library.db`, and releases the lock. Reads and writes on a closed library throw `ObjectDisposedException`.
- **Threads:** Microsoft.Data.Sqlite runs its async methods synchronously, so reads, backups, integrity checks, create and open run on a thread-pool thread, and writes on the writer's. Calling them from the UI thread doesn't block it.
- **Errors:** `LibraryOpenException.Error` is a code (`NotFound`, `AlreadyExists`, `InUse`, `NewerVersion`, `NotALibrary`, `NotWritable`) for the UI to map to a resource string (E13-S08).

### Thumbnails (D078)

Thumbnails are files on disk, not database rows, to keep the database small; at about 20 KB each they're about 2 GB per 100k items.

- **Sharding:** there's one level of 256 folders, named by the last two hex digits of the item ID (`LibraryLayout.GetThumbnailPath`). That's about 400 files per folder at 100k items.
  - The tail of a UUIDv7 is random, so the files spread evenly.
  - Its head is a timestamp and would cluster.
- **Keyed by item:** deleting or regenerating an item's thumbnail touches only its own files. Duplicates get separate thumbnails.
- **Two sizes:** each item has `<item-id>-256.webp` and `<item-id>-512.webp`, WebP at quality 80, 256 and 512 pixels on the longest edge, never upscaled (E03-S04). `IThumbnailCache` finds, writes and deletes them; see `docs/thumbnails.md`.

### Imported package (E07-S09)

A metadata import copies the package to `imports/last.mfcpkg.partial`, matches and merges from that copy, and renames it to `last.mfcpkg` once the merge is saved. The matches that need review are merged from `last.mfcpkg` later, also after a restart. A cancelled or failed import deletes its unfinished copy and keeps the previous one. The next import overwrites a copy that a crash left.

Every import makes a backup first, and at most one is kept for Undo (D931). A backup that a killed import left, or one whose report couldn't be stored, would stay for good, so the import writes its name into `imports/pending-backups.txt` (one file name per line) as soon as the backup exists, and strikes it out when the import ends with the backup deleted or named by its report. The next successful import deletes the backups still listed, after its own report is stored (DNEW-19, extending DNEW-14). A cancelled or failed import deletes only its own backup and leaves the older ones listed. The record is read as untrusted: only a bare file name of the kind the app writes into `backups/` is deleted, and a damaged or unreadable record deletes nothing and fails no import.

### Lock file (D077)

`library.lock` is opened with no sharing (`FileShare.None`) and held for as long as the library is open.

- **No stale locks:** the operating system releases the lock when the process ends, even after a crash.
- **Diagnostics:** the file holds the process ID, machine name and time.
- **Other platforms:** on Android and Linux, .NET maps this to an advisory `flock`, which other .NET processes respect.
- **Errors:** a lock held by another instance gives `InUse`. A lock file that can't be written, e.g. in a read-only folder, gives `NotWritable`.
- **Limitation:** locking over SMB or NFS shares isn't reliable.

## Deleting a library (E02-S07)

`ILibraryDeleter` deletes a library permanently, not to the Recycle Bin, so Windows and Android work the same. `DeleteLibraryCommand` closes the library first if it's the open one, and removes it from the recent list afterwards.

- **Only known files:** `LibraryFiles` lists every file the app writes into a library folder, by exact name. Nothing else is deleted, so the user's own files, media included, stay even inside the library folder.

  | Where | Files |
  |---|---|
  | `<name>.mfc/` | `library.db`, `library.db-wal`, `library.db-shm`, `library.db-journal`, `library.db.restoring`, `library.lock` |
  | `thumbnails/<2 hex digits>/` | `<item-id>-<size>.webp`, `<item-id>-frame-<n>.webp`, and either with `.<32 hex>.tmp` |
  | `backups/` | `library-v<n>-<time>.db`, `library-damaged-<time>.db`, `library-replaced-<time>.db`, and each with `-wal`, `-shm` or `-journal`; `restoring.json`, `restoring.json.tmp` |
  | `backups/before-restore-<time>/`, `backups/restoring-<32 hex>/` | `restore.json`, and the files of `<name>.mfc/`, `covers/`, `search-images/` and `thumbnails/` as in this table |
  | `imports/` | `last.mfcpkg`, `last.mfcpkg.partial`, and either with `-wal`, `-shm` or `-journal`; `pending-backups.txt` |
  | `covers/` | `<32 hex>.webp` (a custom collection cover), and with `.tmp` |
  | `search-images/` | `<32 hex>.webp` (the picture of an image search), and with `.tmp` |

- **Never recursive:** each delete is of one named file, or of a folder that's already empty. A folder that is a link (junction or symbolic link) isn't looked into.
- **Order:** the database is read first, so a `library.db` that isn't a library gives `NotALibrary` and nothing is deleted. Then the lock is taken, so a library open in another instance gives `InUse`. The database goes next; if it can't be deleted, nothing is (`NotWritable`). Then the side files, thumbnails, backups, covers and search pictures, then the lock file, and last the library folder if it's empty. Files that can't be deleted after the database are logged and listed as kept.
- **Cut short:** if the app stops after the database is deleted, the `.mfc` folder keeps some library files and no database. Deleting it again finishes the job: the confirmation says so, and only the known files above go.
- **Confirmation data:** `InspectAsync` reads a closed library's name and item count with plain SQL while holding the lock, so looking doesn't migrate it.
- A new file the app writes into the library folder must be added to `LibraryFiles`, or deleting a library leaves it behind.

## Creating a library (E02-S01-T04)

A new library is the folder `<location>\<name>.mfc`. The create-library dialog suggests `%USERPROFILE%\Media File Classifier` as the location: it's easy to find and back up, and it's outside Documents, which OneDrive often syncs, a risk for an open SQLite database. The folder is created if it doesn't exist. Android picks its own default with E20.

`LibraryLocationRules` checks the name and location in this order and reports the first problem:

1. **Name missing:** the trimmed name is empty.
2. **Name invalid:** it contains a character a Windows folder name can't have (`< > : " / \ | ? *` or a control character), ends with a dot, or is only dots.
3. **Location missing:** no location, or not a full path.
4. **Inside a library:** the location is a `.mfc` folder, or inside one, or a folder with a `library.db`.
5. **Already exists:** `<name>.mfc` exists there and isn't empty.
6. **Not writable:** the app can't create a file in the location, or in its nearest existing parent if it doesn't exist yet. This covers read-only folders and drives, missing permissions and failed disks.
7. **Not enough space:** the drive has less than 1 GB free, which is room for the database, thumbnails and migration backups of a few thousand items.

The dialog runs the same checks as the user types, and creating the library runs them again.

## Connections and pragmas

`LibraryConnectionFactory` opens every connection with these settings:

| Pragma | Value | Why |
|--------|-------|-----|
| `journal_mode` | `WAL` | Readers and the writer don't block each other. |
| `synchronous` | `NORMAL` | Safe with WAL; a power cut can lose the last commits but doesn't corrupt the database. |
| `foreign_keys` | `ON` | SQLite leaves them off by default. |
| `busy_timeout` | 5000 ms | A backstop; the app's own writes never collide (see below). |
| `wal_autocheckpoint` | `0`, on the write connection only | Commits don't checkpoint; a background checkpointer does (see below). |

**FTS5** is compiled into the SQLite build that `SQLitePCLRaw.bundle_e_sqlite3` ships (`sqlite_compileoption_used('ENABLE_FTS5')` returns 1). No extension is loaded (D067). Tests cover both the pragmas and FTS5.

## Write concurrency (D072)

SQLite allows one writer at a time, so all writes go through one `LibraryWriter` per open library.

- **One at a time:** a channel queues the writes, and they run in order on a single connection, each in its own transaction. The app never gets `SQLITE_BUSY` from its own writes.
- **Fair:** a user edit waits only for the write ahead of it, never for a whole import.
- **Reads:** they don't go through the writer. Each read opens its own pooled connection and runs in parallel with the writer, thanks to WAL.
- **Bulk inserts:** `IMediaItemRepository.AddRangeAsync` writes 100 items per transaction, so other writes get their turn between batches.
- **Measured** by the stress test in `WriteConcurrencyTests`: two jobs inserting 10,000 items each, three readers paging, and a user edit every 10 ms. There were no busy errors.

  | | Batches of 500 | Batches of 100 |
  |---|---|---|
  | Edit wait, p50 | 170 ms | 20 ms |
  | Edit wait, max | 240 ms | 45 ms |
  | Read, p99 | | under 30 ms |

  Throughput was the same for both batch sizes.
- **Checkpoints:** SQLite's automatic checkpoint runs inside the commit that fills the WAL past 1000 pages. It copies the WAL into the database file and syncs it, and the write and every write queued behind it wait. On the CI runner (2 CPUs) that took 0.2–2 s, so an edit took up to 3.5 s (MFC-982). The writer turns the automatic checkpoint off. After each write, it asks `WalCheckpointer` for a checkpoint. That runs `PRAGMA wal_checkpoint(PASSIVE)` on its own connection, at most once every 500 ms, and never blocks readers or the writer. Closing the library still checkpoints the rest. Measured on the CI runner with the stress test, five runs before and three after:

  | | Checkpoint in the commit | Checkpoint in the background |
  |---|---|---|
  | Batch, p99 | 195–1320 ms | 66–180 ms |
  | Edit wait, max | 237–2082 ms | 110–315 ms |

  Throughput was about the same.
- **Log size limit (MFC-1236):** background checkpoints alone never make `library.db-wal` smaller. SQLite starts the file over only when a write begins while everything in it is copied and no reader uses it, and under steady writes there is always a newer commit. Three bulk tags on 100,000 items made it 3 GB beside a library of 230 MB. So past 128 MB (`WalCheckpointer.LogSizeLimit`) the checkpointer copies once more and queues a job on the writer that runs `PRAGMA wal_checkpoint(TRUNCATE)` between two writes. It has almost nothing left to copy: writes waited 9 to 51 ms for it on the developer machine. If a large write came in between and more than 4,000 pages (16 MB) are left, it leaves them to the next background checkpoint and tries again, so writes never wait for a large copy.
  - A read that is still using the log holds it up. The job gives up after 50 ms, so writes go on, and tries again after 0.5 s, then up to every 8 s, also when no write follows.
  - **One large transaction** goes past the limit, because nothing can be emptied before it commits. Changing a custom field of 100,000 items makes about 230 MB. The log is emptied after the commit.
  - `DatabaseLogSizeTests` measures it; `MFC_LOG_SIZE_BENCHMARK_ITEMS=100000` for the full size.

- **Rule for callers:** code running inside a write (e.g. the change passed to `IItemMetadataRepository.UpdateAsync`) must not wait for another library write. The writer rejects such a write with `InvalidOperationException` instead of deadlocking.
- **Cancellation:** a queued write is dropped as soon as its token is cancelled. A started write is rolled back if it stops on the token.

## Schema (D071)

The schema is built with EF Core from the domain entities (`docs/domain-model.md`), which are mapped directly.

- **Names:** tables and columns are snake_case: `media_item`, `accepted_from_run_id`.
- **IDs:** canonical 36-character lowercase text. UUIDv7 text sorts in creation order to the millisecond (D066).
- **Times:**
  - A `DateTimeOffset` is stored as INTEGER UTC Unix milliseconds, so date filters and sorts (spec 1.7) run in SQL. Loaded values are UTC.
  - The camera's local "date taken" is a `DateTime`, stored as milliseconds of the same wall-clock time; its offset is in `date_taken_offset`.
  - A `TimeSpan` is stored as INTEGER milliseconds.
- **Hashes:**
  - 128-bit hashes are 32 lowercase hex digits.
  - The 64-bit perceptual hash is an INTEGER with the same bits.
  - `hashes_content_hash` and `hashes_fingerprint` are indexed.
- **Field values:** a JSON string for a text value, a JSON array for a list value.
- **JSON columns:** `FolderRules`, `LibrarySettings` and a job's item IDs are JSON. Serialization is source-generated, so it trims safely on Android.
- **Tags:**
  - `tag` holds the display text. `tag_key` holds the tag in upper case (`ToUpperInvariant`), which EF fills when a row is added.
  - Tags are matched, grouped and keyed by `tag_key`. That matches `TagName`'s `OrdinalIgnoreCase` comparison in every alphabet, where SQLite's `NOCASE` folds only A–Z.
- **Embeddings:** one row per vector, holding a little-endian half-precision BLOB of 2 bytes per dimension (D067).
- **Composite values:** `RunReference`, `FileHashes` and `GeoLocation` are EF complex types, so each part is its own column. EF can't pass a complex type to a constructor, so `MediaItem`, `UserFieldValue`, `TagAssignment` and `TagRejection` have a private parameterless constructor for EF. Those four skip their constructor checks when loaded; the data was checked when it was written.
- **Tag assignments:** an assignment has no ID of its own, so `tag_assignment` has an integer row key.
- **Cascades:**
  - Deleting an item deletes everything it owns: values, runs, tags, keyframes, embeddings and collection memberships.
  - Deleting a run deletes its values and tags.
  - Models and folders can't be deleted while anything refers to them.
- **Duplicate groups (E12-S01):** `duplicate_group` holds a group's type, state and, for an exact group, the shared content hash (unique per type). `duplicate_group_member` lists its items; deleting an item or a group deletes its memberships. Triggers on `media_item` add the old and new content hash to `duplicate_dirty_hash`, in the same transaction, when an item is added or deleted, its hash changes, or it becomes Missing or Excluded or comes back, and another item or an exact group has that hash. So a big import queues only real copies. `IDuplicateGroupRepository.ReconcileAsync` works that queue off on the writer: Missing and Excluded items aren't members, a group with fewer than two members is deleted, and a new member opens a Resolved or Ignored group again.
- **Visual near-duplicates (E12-S02, schema 21):** a visual group is a `duplicate_group` of type Visual, with no content hash. Triggers add an item to `duplicate_dirty_item`, in the same transaction, when it's added with hashes, its perceptual hash, content hash or Missing/Excluded status changes, its whole-item embedding or keyframes are written or removed, its duration is stored or changes, or it's deleted. A change also queues the item's exact copies (they share one place in a visual group), and a deleted item queues its visual group mates. Queuing again replaces the entry with a new `seq`, so a check that read the old entry never takes the newer change off. Matching runs outside the database (`VisualDuplicateDetector`); `IVisualDuplicateRepository.ApplyAsync` then replaces the groups within the checked scope in one write: each new group keeps the ID and state of the old group it overlaps most, and a new member opens a Resolved or Ignored group again.
- **Duplicate resolution log (E12-S04, schema 22):** `duplicate_resolution` has one row per resolution or ignore: the group ID (no foreign key, because the group dissolves when its members are removed), the group type, kind (Resolved or Ignored), keeper, the option flags (merge, remove, trash), the time, the undone time and the merge record (what the merge added, as JSON, for undo). `duplicate_resolution_member` has a row per member with the item, a snapshot of its path, the action (Kept, Removed, Trashed, TrashSkipped, TrashFailed, Ignored, Retained, TrashRequested) and the reason. Entries are kept forever. The entry and the group's new state are written in one transaction, and only while the group is Open.
- **Review state (E08-S01, schema 23):** `media_item.review_status` (Unreviewed 0, Reviewed 1) and `review_outcome` (Accepted 0, Edited 1, Rejected 2; null exactly while Unreviewed). `review_status_changed_at` is the review date. Items reviewed before schema 23 became Accepted. `ix_media_item_review_queue` on (`review_status`, `status`, `imported_at`, `id`) serves the review queue. The migration's Down uses a plain `ALTER TABLE … DROP COLUMN`, because EF's table rebuild breaks the triggers on `media_item`.
- **Staged runs (E08-S06-T03, schema 25):** `analysis_run.is_staged` marks a completed run stored for review: neither active nor a previous run, never pruned by retention, and replaced when a newer run of its analyzer is applied. The partial index `ix_analysis_run_staged` (on `item_id`, where staged) serves the New suggestions scope. The Down migration uses a plain `ALTER TABLE … DROP COLUMN`, like schema 23.
- **Search history (E09-S08, schema 29):** `search_history_entry` has one row per search the user ran: mode (Text 0, Similar 1, Image 2), the trimmed text, the filters as filter-state JSON, the similar items (a JSON array, no foreign key: an entry outlives its items), the name shown (first similar item or picture file name), the stored picture's file name for an image search, the time and `match_key` (mode, upper-cased text, filters, items or the picture's SHA-256), unique. Recording deletes the row with the same key, inserts the new one and trims to the newest 50 in one write. The pictures are 512 px WebP copies in the library's `search-images` folder; copies no row uses are deleted after each change.
- **Metadata import report (E07-S09, schema 32):** the report of the last import only (D935). `package_import` has at most one row: the package, the times, the pre-import backup's file name (null when Undo is over) and the footer's numbers as JSON. `package_import_item` has one row per package item with how it matched and the user's decision; its `package_import_match` and `package_import_conflict` rows are deleted with it. A tag conflict keeps the incoming tag's other-language form (`incoming_other_form`, `incoming_is_other_form_derived`), so taking it keeps a form the dictionary doesn't know. Library items aren't foreign keys, so the report still lists a match whose item was removed.
- **RAW and JPEG pairs (E03-S08-T06, schema 33):** `item_pair` has one row per hidden item: the item, the main item that stands for it, and the time. Both files keep their own `media_item`; deleting either deletes the row. It's a table and not a column, so rewriting an item can't lose the link.
  - Triggers on `technical_metadata`, `media_item` and `item_pair` add the RAW files whose pair may have changed to `item_pair_dirty`, in the same transaction: when a RAW, JPEG or HEIC file gets its metadata, its format or capture date changes, it's moved or renamed, or it becomes Missing or Excluded or comes back. A picture without a RAW file next to it queues nothing.
  - `ix_media_item_path_nocase` on (`folder_id`, `path` ignoring case) finds the files with the same path up to the last dot. `NOCASE` folds only A–Z, so names in other alphabets must have the same case.
  - `ItemPairUpdater` works the queue off outside the write; `IItemPairRepository.ApplyAsync` checks each change again in the write, and one that no longer fits the files stays queued.
  - Lists and counts leave hidden items out with `HiddenItems.WithoutHidden` or `IsShown`, and `search_document.excluded` is 1 for them too. A new query that lists or counts items for the user must do the same. The metadata export, the backup and the maintenance read every file.
  - The migration queues all RAW files, so they are paired when the library opens. Its Down deletes the pairs, and the hidden items show again.
- **Edit history (E07-S07, schema 34):** `metadata_log_operation` has one row per operation: its ID (unique), kind, start and last change, number of items, job, the names for its title as JSON, the operation it undoes and when it was undone. `metadata_log_change` has one row per item and field or tag it changed: the key (`field:Title`, `tag:CAT`, `custom:<id>`, or `first` for a first analysis or import, without values), the time, the old value and source, a fingerprint of the new state and, for operations on tags across the library, the tag's old rows as JSON. Changes are deleted with their operation and with their item. A change takes about 190 bytes with its indexes.
  - `library.history_started_at` is when the history begins: the library's creation, or its upgrade to schema 34. Nothing is made up for earlier edits.
  - `library.settings` holds how long the history is kept: 30 days, 90 days, one year (the default), two years or forever. Clearing the history sets `history_started_at` to that moment.
  - **Pruning (schema 37):** `metadata_log_operation.is_pruned` marks an operation that is being deleted. One transaction marks the old operations, gives them a new ID and deletes the `tag_operation` rows and the deleted custom fields and choices that belong to them. Then the rows go in batches of at most 2,000 changes, so other writes get their turn. A stopped run goes on with the next one. EF hides marked operations with a query filter; raw SQL on `metadata_log_operation` must filter on `is_pruned` itself. The file doesn't shrink: SQLite uses the freed pages again. See [metadata-service.md](metadata-service.md).
  - The log is in backups, which copy the whole database, and not in packages. See [metadata-service.md](metadata-service.md).
- **Tag rules and operations (E07-S05, schema 35):** `tag_rule` has one row per tag that AI results and file keywords may not use: the tag, and the name it becomes, or null when it is blocked. `tag_operation` has one row per rename, merge or delete of a tag in the whole library: its tags, state, job, item counts, and the rules it changed as JSON, so they can be taken back. The changes of the items are in the edit history. See [tag-management.md](tag-management.md).
- **Custom fields (E07-S06, schema 36):** `custom_field` and `custom_field_choice` hold the definitions, and `custom_value` one row per item and field.
  - A deleted field or choice keeps its row with `deleted_at` and `deleted_by` (the operation), so the history can name it and an undo can bring it back. Every query of live fields must filter on `deleted_at`; the unique name indexes do. Pruning the history must delete the rows of the operations it removes.
  - `custom_value` repeats the field's `type`. `text` holds a text, `choice_id` a choice, and `number` a number, a date (`DateOnly.DayNumber`) or a rating, so filters and sorting use one index (`field_id`, `number`, `item_id`).
  - Texts and choice names are in `search_text.other`.
  - **Saved searches (schema 38):** `saved_search.sort_field_id` is the field a search is sorted by, null for the built-in orders. It has no foreign key: the ID stays when the field is deleted, so an undo brings the order back, and until then the search runs in the default order.
  - `package_import_conflict.custom_field_id` names the field of an import conflict.
- **Metadata updates:** `IItemMetadataRepository.UpdateAsync` loads the item's rows into an `ItemMetadata`, applies the domain change, and replaces the item's rows, all in one write.

### Schema versions and migrations

- **Version table:** each EF migration is one schema version. `schema_version` (EF's migrations history table) lists the applied ones, and `library.schema_version` holds their count. A test checks that the count equals `Library.CurrentSchemaVersion`.
- **On open:**
  - If migrations are pending, the database is copied with `VACUUM INTO` to `backups/library-v<old>-<time>.db`, then migrated. The time has milliseconds, `yyyyMMdd-HHmmss-fff`.
  - `library.schema_version` is set to the migration count on every open, so a version left stale by a crash between migrating and updating it is repaired.
  - A library with migrations the app doesn't know fails with `NewerVersion`.
  - A database with no migrations fails with `NotALibrary` and is left untouched.
- **Adding a migration:**
  1. Change the domain model or its mapping in `Database/Configurations`.
  2. Run:
     ```powershell
     dotnet tool restore
     dotnet ef migrations add <Name> -p src/MediaFileClassifier.Infrastructure.DataAccess -s src/MediaFileClassifier.Infrastructure.DataAccess -o Migrations
     ```
  3. Raise `Library.CurrentSchemaVersion` by one.
  4. Run the tests. `LibraryStoreTests.OpenAsync_LibraryAtEachOlderVersion_BacksUpAndUpgradesKeepingData` rolls a library back to every older version and upgrades it again. It also checks that the upgraded columns match a new library's, and that an item keeps its values and can save new ones.
- **Generated code:** files in `Migrations/` are marked `generated_code` in `.editorconfig`, so the style analyzers skip them. EF can't index complex-type columns, so the hash indexes are hand-written SQL in the initial migration.

### Reading a consistent snapshot

A read of several queries that must agree (the activity page, a transcript, the search list, a package export, the import report) goes through `ReadSnapshot.BeginSnapshotAsync`, which opens a **deferred** transaction. EF's default `BeginTransactionAsync` is `BEGIN IMMEDIATE` in this app, which takes the write lock, so a read built on it waits for a long write such as a metadata import's merge or fails with "database is locked". A deferred transaction reads one snapshot in WAL mode and never waits for the writer. Use it for every new multi-query read.

## Integrity check and backup (D073)

Backups the user or the schedule makes are `.mfcbackup` files: see [library-backup-format.md](library-backup-format.md).

`IOpenLibrary.Maintenance` provides three operations:

- **`CheckIntegrityAsync`:** runs `PRAGMA integrity_check` on its own connection; writes can continue.
- **`BackupAsync(path)`:** runs `VACUUM INTO` on its own connection.
  - It reads one consistent snapshot, so writes can continue.
  - The copy is compacted and self-contained, in rollback-journal mode with no `-wal` file. Put it in a `<name>.mfc` folder and it opens as a library.
  - A test takes a backup during a 10,000-item import and opens it.
  - It can report progress, estimated from the size of the copy. Cancelling stops the copy, and also the integrity check, in the middle. An unfinished copy is deleted. Closing the library cancels a running copy.
- **`OptimizeAsync(vacuum)`:** runs `ANALYZE`, and optionally `VACUUM` first. It's queued on the writer.

## Restoring a library (MFC-365)

`RestoreLibraryFromBackupCommand` replaces the data of the open library with a backup of it: a `.mfcbackup` file, one of the app's own `.db` copies, or data an earlier restore replaced. `UndoLibraryRestoreCommand` takes the last restore back.

1. **Unpack and check**, while the library is open: the backup goes to `backups/restoring-<32 hex>/`, on the library's own drive, and its database is checked. A cancel, a full drive or a bad file ends here and changes nothing.
2. **Close** the library through `LibrarySwitcher`. From here nothing cancels the restore.
3. **Swap** (`LibraryReplacement`): the library's database, WAL, covers and search pictures are moved to `backups/before-restore-<time>/`, and the unpacked ones into the library. Only renames on one volume. Thumbnails the library lacks are added.
4. **Open** the library, which updates an older schema. If it doesn't open, the old data is put back.

**The journal:** `backups/restoring.json` is written and flushed to the disk before the first rename and deleted after the last. It names both places and which files each side had, so every step can be repeated.

| What happens | Result |
|---|---|
| A rename fails | Everything is moved back, and the old library opens |
| Moving back fails too | The journal stays, and the next open moves the files back |
| The app is killed during the swap | The next open gives the old library back |
| The app is killed while old data is put back | The next open finishes putting it back |
| The app is killed during that recovery | The open after it goes on |
| The old database disappears before it's put back | The next open keeps the database the library has, and logs it |
| The journal can't be deleted | The old files are in place. The library doesn't open (`NotWritable`) until the journal can be deleted |

While a journal is there, no other swap starts, the clean-up deletes nothing, and `FindDatabase` names the database that the next open puts in place, also when the backup's one is still in the library folder. Failures say which case it was; with `NotPutBack`, `DataPath` is the old database.

**Another library opened meanwhile** stays open. The restored data is in place, and the result has `OtherIsOpen`.

**Undo** swaps the kept data back, and keeps what it replaces for 14 days too. It's offered for the last restore only. After an undo, the restore before it is the last one.

**Clean-up** (`KeptLibraryCleanup`) runs in the background after a library opens:
- It deletes `restoring-*` folders that a killed restore left, and `before-restore-*` folders and `library-replaced-*` files that are 14 days old, by known file names only.
- Each expired database is checked first. A damaged one is renamed to `library-damaged-<time>.db` and stays for good; its covers and search pictures are deleted. One that can't be read at the moment stays as it is until the next clean-up.
- A restore or undo stops it, and it starts again when the library is opened again.

**A backup that can't be read**, because its drive is gone or another program holds it, gives `BackupNotReadable` (`RestoreSourceState.NotReadable`), never "damaged".

**A restored library that doesn't open:** the copy that updating its older schema made is deleted when the old data is put back. Otherwise the backup's older data would be the library's newest `library-v*` copy.

**The import report after a restore:** the imported package's copy (`imports/last.mfcpkg`) isn't in a backup and isn't swapped. The report uses it only if its size and export time match; otherwise the package has to be imported again.

**FAT32** can't hold a database of 4 GB or more. A restore to such a drive is refused before unpacking (`FileTooLarge`).

**Restoring only the database**, after a failed integrity check or for Undo import, uses the same swap (`ILibraryStore.ReplaceDatabaseAsync`). The replaced database is kept as `library-damaged-*` in the first case and as `library-replaced-*` in the second (MFC-1196). If the check after it can't run, the result has no `Report`, but still says where the old database is. A library switch or close during the swap of either waits until it has ended, for Undo import until the whole undo has (`LibrarySwitcher.RunUninterruptedAsync`). Whatever needs both pauses the clean-up (`KeptLibraryCleanup.PauseAsync`) before it takes the switcher's turn; the other order can deadlock. Before 1.9.0, Undo import could leave its database as `library-damaged-*`; those can't be told from damaged ones, so they stay.

**Before a restore:**
- `GetRestorableBackupsQuery` lists what the open library can be restored from: its `.mfcbackup` files in the backup folder (by library ID), the `library-v*` copies and the `before-restore-*` data. A `library-v*` copy was made before an import if the import report or `pending-backups.txt` names it, or its schema is the current one; otherwise before an update. Damaged databases aren't listed. The content isn't checked.
- `CheckLibraryBackupQuery` checks the picked file, and says whether it's of the open library, needs an update, how much room is missing, and where its library is if this computer has it already. A file that is gone or can't be opened is `NotReadable`.

**Restoring as a new library** (`RestoreLibraryAsNewCommand`), for a backup of another library or when none is open:
1. If the open library or a reachable recent one has the backup's ID, nothing is restored, and the result names its folder: two libraries with one ID would be taken for the same. This is checked again after unpacking, and only one such restore runs at a time. `AllowSecondCopy` skips it for a library that doesn't open, so its backup still works; the damaged library stays as it is.
2. The name and location follow the rules of a new library ("Creating a library").
3. The backup is unpacked and checked in `mfcrestore-<library ID>-<32 hex>.partial`, next to the new folder and locked, and gets the new name in its database. A cancel ends here.
4. The folder is renamed to `<name>.mfc`. A folder or file that has appeared there stays, and the restore fails. An empty folder is used.
5. `OpenLibraryCommand` opens it, and the library open before is left as in any switch. If it doesn't open, `ILibraryDeleter` deletes the new library, by known file names, and the open library stays open.

A failure or cancel also deletes the folders it made above the library, if they're empty, and leaves an empty folder that was there. After a kill while unpacking, the next restore of the same library into that folder deletes the `.partial` one, unless it's locked. After a kill before step 5, the library is whole and can be opened.

## Automatic backups (MFC-368)

Off unless the user turns them on, per library, in the app settings under `backups.<library ID>` (`LibraryBackupSettings`).

- **Controls:** Settings ▸ Library ▸ Backups (`LibraryBackupsSectionViewModel`), and the offer of weekly backups in the backup window, made once per library after a backup by hand, when it has been on screen. The section shows that a backup is due only when nothing is putting it off (`LibraryBackupScheduler.IsPutOff`), and a failure only while the schedule is on.

- **When:** `BackupSchedule` says when one is due: a day, seven days or a calendar month after the last successful backup of any kind. That time is remembered in the app settings, not read from the folder. A last backup more than a day in the future counts as unknown.
- **Start:** `LibraryBackupScheduler` looks once a minute while a library is open and `AutomaticBackupTiming` decides: five minutes after opening or after a changed choice, a day after a failed or cancelled try. When the folder's drive wasn't connected, it looks for it every five minutes and starts once it's back. It waits for a metadata import, another library task, a restore, and an open backup or restore window.
- **Run:** `LibraryBackupRunner` makes manual and automatic backups, one at a time, so the status bar and the quit guard see both. A cancel by the user, a restore, a switch or quitting isn't a failure.
- **Pruning:** `BackUpLibraryCommand` with `KeepLast` deletes older ones once the new backup is made (`AutomaticBackupPruner`). Only the info part counts: the library ID and the automatic mark. Manual backups, other libraries' backups, damaged files, backups of a newer app version and those dated more than a day after the new one stay and aren't counted. `DeleteAutomaticAsync` reads the info part again before it deletes; a file in use is tried again after the next backup. Nothing is deleted while a restore window is open (`RestoreChoice`): show such windows through `RestoreChoiceDialogs`.

## Android notes (D004)

- **SQLite build:** the same `e_sqlite3` build ships on Android. E01-SP02 checks WAL and FTS5 there.
- **EF Core startup:** a compiled model (`dotnet ef dbcontext optimize`) would cut startup time and keep trimming safe. It isn't used yet; add it with the Android head.
