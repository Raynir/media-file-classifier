# Library package format

The format for exporting a library and importing it on another device (E01-S09). It serves:

- metadata backup and transfer (spec 3.13),
- taking a desktop library to the Android app (D004, E20-S03),
- sending phone changes back to the desktop (E20-S08).

This is a specification only. The writer is E07-S08, the reader and merge are E07-S09, and the phone side is E20. The merge rules below are final (E07-S09-T03).

Decisions: D074 (container and contents), D075 (versioning), D076 (merge rules).

## Contents (E01-S09-T01)

A package holds what a target device needs to search the media without analysing it again (spec 3.13), and nothing that is tied to the source machine.

### Included

| Data | Domain source | Notes |
|------|---------------|-------|
| Library name and active search model | `Library.Name`, `LibrarySettings.ActiveSearchModelId` | The name is the default for a new library on import. |
| Indexed folder definitions | `IndexedFolder.Id`, `Rules` | Plus a **label**: the last segment of `DisplayPath` (e.g. `Photos`). |
| Items | `MediaItem` | Relative path, media type, size, file dates, import date, review status, favorite flag. |
| Fingerprints, content hashes, perceptual hashes | `MediaItem.Hashes` | Needed to match files on the target (E01-S06). |
| Technical metadata | `TechnicalMetadata`, `TechnicalFieldValue` | Including the raw JSON, scrubbed of absolute paths (see below). |
| Keyframes | `Keyframe` | For per-frame embeddings and video seeking. |
| User values with provenance | `UserFieldValue` | Origin, `RunReference` snapshot, update date, suggestion run. |
| AI values with provenance | `AnalysisRun`, `AiFieldValue` | **Active runs only**: each analyzer's active completed run, with its rejected-in-review date. |
| Tags | `TagAssignment` | Technical and user tags, and the AI tags of the included runs. |
| Rejected tags | `TagRejection` | Tombstones, so removed tags don't come back on the target. |
| Collections and memberships | `Collection`, `CollectionMembership` | |
| Saved searches | `SavedSearch` | Folder filters refer to folder IDs in the package. |
| Custom fields and their values | `CustomField`, `CustomFieldChoice`, `CustomFieldEntry` | Since 1.1. For a whole library every field, otherwise those an included item has a value of or a saved search is sorted or filtered by, each with all its choices. Deleted fields and choices are left out. |
| Model registrations | `ModelRegistration` | Every model an included run or embedding refers to. |
| Embeddings | `Embedding` | **By default only the active search model's.** Export options: all models, or none (E07-S08-T02). |

### Excluded

| Data | Why |
|------|-----|
| Thumbnails | Regenerated on the target device. |
| Absolute machine paths: `IndexedFolder.DisplayPath`, `PlatformHandle` | Meaningless on another device, and private. |
| Absolute paths inside `TechnicalMetadata.RawMetadataJson` | The E03-S03 extractors read streams, so their dumps hold no file paths. As a safeguard the writer removes the keys `SourceFile`, `Directory`, `FileName`, `FilePath`, `Path`, `FullPath` and `FileSource` (any case, any depth), and every string value that contains an absolute path (`C:\…`, `C:/…`, `\\server\…`, or a rooted Unix path with two or more segments); an array element that is such a string is removed. Extraction warning details and a saved image search's image name get the same check (E07-S08-T01). |
| Device-local data of newer Stories | Collection cover files (a local picture), tag suggestions, analyzer states, duplicate groups and their resolution log, search history and the activity log (E07-S08-T01). |
| Folder volume labels and IDs, monitoring modes | Device-specific. |
| App settings, and `LibrarySettings` other than the active search model | Device preferences, e.g. whether to analyse automatically. |
| API keys and other secrets | Never exported. |
| Previous (inactive) analysis runs | Only used to compare runs in review (E08-S06). About 15–20% of a library's size (`docs/domain-model.md`). |
| Failed, running and pending runs, and run errors | Device-local processing state. |
| Processing jobs | Device-local processing state. |
| Item processing status and status reason | The target works out its own status from its own files. The source status is kept in the package for information only. |
| Items with status `Excluded` | The user removed them from the library (E02-S10). |
| Runs that are staged for review, and the AI values, tags and transcripts of runs that aren't in the package | Only applied runs travel; a user value whose suggestion run stays home loses that link. |
| Embeddings of other models, unless the user ticks "all models" | Size: about 150 MB per model at 100k items (512 dimensions, half precision, ~1.5 vectors per item). |

### Scope

The export scope is the whole library, selected folders, or the current selection (E07-S08). A partial package contains the scoped items and only the folders, collections, runs, models, keyframes and embeddings they refer to; a folders export also holds the chosen folders when they have no items. Collections keep only the memberships of included items, and a collection in the package brings its parents, so the tree stays whole. A collection's cover item is kept only when that item is in the package. Saved searches are library-level and go into every package, whatever the scope. Every item except `Excluded` ones is exported, whatever its status, including discovered items without hashes.

## Container (E01-S09-T02)

**The package is a single SQLite database file (D074).** Every platform already uses SQLite (D003), so no new parser is needed, and:

- the writer and reader stream row by row, which keeps memory low on the phone (E20-S03);
- embeddings stay binary BLOBs in the D067 layout, with no base64;
- the import attaches the package to the library (`ATTACH`) and validates and merges with SQL;
- old packages are upgraded with ordinary migrations (see Versioning).

It isn't human-readable. The optional flat JSON/CSV export (E07-S08-T03) covers that, and isn't a package.

### File

- **Extension:** `.mfcpkg` (fixed in E07-S08-T01).
- **`PRAGMA application_id`** = `0x4D464350` (`MFCP`), so the reader recognises a package before reading any table.
- The writer creates the file as a hidden `.<file name>.<id>.tmp` next to the destination, fills it in one transaction (the keys aren't enforced while rows go in, which made a large export grow with the square of its items; `PRAGMA foreign_key_check` runs before the commit and fails the export if a row points at a missing row), runs `VACUUM`, and renames it onto the destination only when it's complete. A partial file is never left at the destination; a cancelled or failed export deletes the temp file, and the next export to the same destination deletes temp files a crash left.
- The writer reads the library in one read transaction, so the package is a consistent snapshot even while jobs write to the library (the WAL can't be checkpointed past it while the export runs).
- `journal_mode` is `DELETE`, so the package is one file with no `-wal` or `-shm` companions.

### Encoding

The package defines its own encodings, so it stays a stable contract even when the library schema (E01-S03) changes.

| Kind | Encoding |
|------|----------|
| IDs (`Id<T>`, UUIDv7, D066) | 16-byte BLOB, RFC 9562 byte order (`Guid.ToByteArray(bigEndian: true)`). |
| Timestamps (`DateTimeOffset`) | TEXT, ISO 8601 round-trip format with offset (`"o"`). |
| `DateTaken` | TEXT, ISO 8601 without offset, plus the offset in its own column (as in the domain). |
| Durations and keyframe timestamps | INTEGER, milliseconds. |
| Fingerprint and content hash (`UInt128`) | 16-byte BLOB, big-endian. |
| Perceptual hash (`ulong`) | 8-byte BLOB, big-endian. |
| Enums | TEXT, the member name (e.g. `AnimatedImage`), never the number. |
| Field values (`FieldValue`) | `value` TEXT for text values, a JSON array of strings for lists; `is_list` 0 or 1; `other_form` the text's form in the other language (D035) or NULL. |
| `RunReference` snapshots | JSON object: `run_id`, `analyzer`, `model_id` (UUID strings), `prompt_version` (or null), `run_at` (ISO 8601). |
| Folder rules | One column per rule; include and exclude patterns as JSON arrays of strings. |
| Saved search filters | `filters_json` as in the domain; similar-item lists as a JSON array of UUID strings. |
| Extraction warnings | JSON array of `{"code", "detail"}` objects. |
| Booleans | INTEGER 0 or 1. |
| Embedding vectors | BLOB, L2-normalised, little-endian half precision (D067). |
| Relative paths | TEXT, `/`-separated, as `RelativePath` in the domain. |
| Custom field values | TEXT: the text, a number with a dot, a date as `2026-12-24`, or 1 to 5 for a rating. A choice is in `choice_id`, and `value` is NULL. |

### Tables

Format 1.1; 1.0 was fixed by E07-S08-T01 (`PackageSchema` in `Infrastructure.DataAccess/LibraryPackages`). Foreign keys are declared; the validator runs `PRAGMA foreign_key_check`. Nullable columns are those whose domain property is optional.

| Table | Key | Columns |
|-------|-----|---------|
| `manifest` | `key` | `value` (see below) |
| `library` | — (one row) | `id`, `name`, `active_search_model_id` |
| `folders` | `id` | `label`, `include_subfolders`, `include_patterns`, `exclude_patterns`, `include_hidden`, `include_cloud_placeholders`, `selected_files_only`, `added_at` |
| `items` | `id` | `folder_id`, `path`, `media_type`, `size_bytes`, `file_created_at`, `file_modified_at`, `imported_at`, `fingerprint`, `content_hash`, `perceptual_hash`, `review_status`, `review_status_changed_at`, `review_outcome`, `is_favorite`, `favorite_changed_at`, `source_status` |
| `technical_metadata` | `item_id` | `width`, `height`, `orientation`, `duration_ms`, `frame_count`, `loop_count`, `frame_rate`, `container_format`, `mime_type`, `video_codec`, `audio_codec`, `has_audio`, `color_space`, `bit_rate`, `date_taken`, `date_taken_offset_minutes`, `date_taken_source`, `camera_make`, `camera_model`, `lens_model`, `latitude`, `longitude`, `altitude_meters`, `raw_metadata_json`, `warnings`, `extracted_at` |
| `technical_field_values` | `item_id`, `field` | `value`, `is_list`, `other_form`, `read_at` |
| `keyframes` | `id` | `item_id`, `keyframe_index`, `timestamp_ms`, `frame_number`, `perceptual_hash` |
| `model_registrations` | `id` | `provider_id`, `model_name`, `version`, `file_hash`, `embedding_dimension`, `registered_at` |
| `analysis_runs` | `id` | `item_id`, `analyzer`, `provider_id`, `model_id`, `model_version`, `prompt_version`, `started_at`, `completed_at`, `rejected_at` |
| `ai_field_values` | `run_id`, `field` | `item_id`, `value`, `is_list`, `other_form`, `model_id`, `confidence`, `created_at` |
| `user_field_values` | `item_id`, `field` | `value`, `is_list`, `other_form`, `origin`, `accepted_from`, `suggestion_run_id`, `updated_at` |
| `tag_assignments` | none (rowid) | `item_id`, `tag`, `source`, `run_id`, `model_id`, `confidence`, `origin`, `accepted_from`, `other_form`, `other_form_derived`, `created_at` |
| `tag_rejections` | `item_id`, `tag` | `rejected_from`, `rejected_at` |
| `transcripts` | `item_id` | `run_id`, `kind`, `language`, `created_at` |
| `transcript_segments` | `item_id`, `segment_index` | `start_ms`, `end_ms`, `text` |
| `collections` | `id` | `name`, `parent_id`, `created_at`, `cover_item_id`, `include_sub_collections` |
| `collection_memberships` | `collection_id`, `item_id` | `added_at`, `position` |
| `saved_searches` | `id` | `name`, `kind`, `query_text`, `filters_json`, `sort`, `sort_descending`, `sort_field_id` (1.1), `similar_item_ids`, `similar_name`, `image_name`, `image_embedding`, `image_model_id`, `image_copy`, `created_at`, `updated_at` |
| `embeddings` | `id` | `item_id`, `model_id`, `kind`, `keyframe_id`, `dimension`, `vector`, `created_at` |
| `custom_fields` (1.1) | `id` | `name`, `type`, `unit`, `position`, `created_at` |
| `custom_field_choices` (1.1) | `id` | `field_id`, `name`, `position` |
| `custom_field_values` (1.1) | `item_id`, `field_id` | `value`, `choice_id`, `updated_at` |

`model_registrations` holds every model an included run, AI value, tag, embedding or saved image search refers to, and the active search model. A transcript goes only with its run. Saved image searches keep their image embedding (half precision, like embeddings) and the copy of the query image.

`suggestion_run_id` is kept only when that run is in the package; otherwise it's empty.

### Manifest

| Key | Example | Meaning |
|-----|---------|---------|
| `format_version` | `1.1` | Package format, `MAJOR.MINOR` (see Versioning). |
| `package_id` | UUIDv7 | Identifies this package, for the import report and repeat imports. |
| `created_at` | `2027-03-01T10:15:00.0000000+00:00` | Export date. |
| `app_name` | `MediaFileClassifier` | Writer. |
| `app_version` | `1.4.0` | Writer's app version. |
| `app_platform` | `windows` or `android` | Writer's platform. |
| `source_schema_version` | `7` | The source library's schema version. For information only. |
| `source_library_id` | UUIDv7 | `Library.Id` of the source. |
| `scope` | `library`, `folders` or `selection` | What was exported. |
| `embedding_models` | JSON array of model IDs | Models whose embeddings are included; empty if none. |
| `item_count` | `48213` | For progress and validation. |

Readers ignore manifest keys they don't know.

### Size

Roughly, for 100k items: the metadata is 0.5–1 GB (the active AI layer alone is about 0.45 GB, `docs/domain-model.md`), plus about 150 MB per included embedding model.

## Versioning and compatibility (E01-S09-T03)

**The package has its own format version, `MAJOR.MINOR`, independent of the library schema version (D075).**

### Format version and schema version

- The library schema version (`Library.SchemaVersion`, E01-S03) changes with every migration, including internal tables such as jobs and caches. The package format changes only when the **package's** tables or encodings change.
- A schema migration that touches exported data must update the writer's mapping. A round-trip test (export, then import into an empty library, then compare) catches a mapping that wasn't updated.
- `source_schema_version` in the manifest is for diagnostics only. The reader never decides anything from it.
- The first implemented format (E07-S08) is `1.0`.
- `1.1` (MFC-1227) adds the three tables of custom fields, and `saved_searches.sort_field_id` (MFC-1228). An import maps that ID to the library's own field; a search whose field was deleted gets the default order: relevance, or the newest first if it has only filters. A 1.0 package without them still opens; a 1.1 package that lacks one is refused, and an app that reads 1.0 ignores them.

### What bumps which number

| Change | Bump |
|--------|------|
| A new table, or a new nullable column | MINOR |
| A new manifest key | MINOR |
| A new enum value (e.g. a new `DescriptiveField`) | MINOR |
| A removed or renamed table or column, or a column that becomes required | MAJOR |
| A changed encoding (e.g. vector layout, ID byte order) | MAJOR |
| A changed meaning of an existing column | MAJOR |

### Reading rules

| Package | What happens |
|---------|--------------|
| Not a SQLite file, wrong `application_id`, or no manifest | Refused: "This file isn't a Media File Classifier library package." |
| Same MAJOR, any MINOR | Imported. Tables and columns the reader doesn't know are ignored. Rows with an enum value it doesn't know are skipped. The import report says how much was skipped and suggests updating the app. |
| Older MAJOR, still supported | Copied to a temporary file and upgraded one major version at a time (1→2→3), then imported. The original file isn't changed. |
| Older MAJOR, no longer supported | Refused: "This package was made by Media File Classifier {app_version} (format {format_version}), which this version can no longer read." |
| Newer MAJOR | Refused: "This package was made by Media File Classifier {app_version} (format {format_version}). This app reads format {major}.x. Update the app to import it." |
| Fails validation (`PRAGMA integrity_check`, foreign keys, item count) | Refused, with the reason, before anything is merged. |

- Each MAJOR bump ships an upgrade step from the previous MAJOR. Steps are kept as long as that format is supported; dropping support for an old format needs a decision.
- The desktop app and the Android app (D058 version lines) both write the newest format they know. Because MINOR changes stay readable, a phone that is a minor version behind can still import a desktop package.
- A MAJOR bump is a breaking change in the sense of D058 (2.0.0).

### Reader (E07-S09-T01)

`ILibraryPackageReader` (`Infrastructure.DataAccess/LibraryPackages/LibraryPackageReader`) opens a package for import and never changes the user's file:

1. The validator checks the file. A missing, locked or inaccessible file is **Unreadable** (the import dialog offers Try again); garbage before the `application_id` is read is **NotAPackage**, and SQLite reporting corruption after it is **Damaged**.
2. **Current MAJOR** (any MINOR): read in place, read-only, with short-lived connections. A newer MINOR is flagged (`IsNewerMinor`); an item whose media type this app doesn't know is read with no media type, and the caller skips and counts it.
3. **Older MAJOR with upgrade steps:** the file is copied to the app's cache folder (`cache/package-import/<id>.mfcpkg`), each step (`IPackageUpgradeStep`, one per MAJOR in `PackageUpgradeSteps`) runs in its own transaction and sets `format_version` to the next `MAJOR.0`, and the validator checks the upgraded copy. A step that fails on the package's data refuses it as damaged; a copy that can't be made or opened (disk full, locked) is unreadable, so the user can try again. The copy is deleted when the opened package is disposed (after the last open read), on refusal and on cancel; the next upgrade deletes copies a crash left. Format 1.0 is the first, so no steps ship yet.
4. **Older MAJOR without steps** and **newer MAJOR** are refused with the validator's problem and the writer's manifest, for the messages above.

The opened package gives the manifest, the summary counts, the folders (ID and label) and a stream of each item's match keys (ID, folder, relative path, media type, size, file dates, hashes) for the matching (T02); SQLite reads synchronously, so enumerate it off the UI thread. The merge (T03) attaches `ReadPath` to the library.

### Item matching (E07-S09-T02)

`PackageItemMatcher` (`UseCases/LibraryPackages/ImportPackage`) matches every package item to the open library and maps the package's folders. It only reads; the merge (T03) writes.

- **Order:** the same item ID first (D076), then `IFileMatcher` (content hash, fingerprint plus size, perceptual hash, file name and metadata, D121). Items the user removed (`Excluded`) are left out of every tier, so a lower tier can still find a live file (`FileMatcherOptions.SkipExcluded`); a removed item with the same ID isn't a match either.
- **Outcomes:** **Matched** (ID, content hash, fingerprint) merges automatically into **each** candidate, so a file the library holds twice gets the metadata twice (D076). **Needs review** (look-alike, name and metadata) lists the candidates best first, with the look-alike **similarity** `(64 − distance) × 100 / 64`, rounded down (87–100 %). **Unmatched** has the reason *Not found*, or *Its folder isn't in this library* when its package folder maps to no library folder. An item with a media type this app doesn't know is skipped and counted (D075).
- **Folders** map in this order: the same folder ID (a package from this library); else the library folder holding most of the folder's automatically matched items (a tie goes on to the next rule), with the most common **path offset** between the two sides: a package folder `D:\Photos\2024` imported into a library folder `E:\Photos` adds `2024/`, the other way round it strips it; else the only library folder whose last name is the package folder's label, ignoring case; else none. `PackageFolderMap.Map(FolderValue)` rewrites a saved search's folder filter with it and counts the folders it drops.
- **Result:** one in-memory `PackageMatchResult` with every item's match in package ID order, the counts per outcome and per kind, and the folder map; about 10–20 MB for 100k items. Lookups go in batches of 500 items, and progress is reported per batch.
- **Test set:** `ImportTestSet` (Infrastructure tests) writes a source library with the real writer and matches it against a target library with a file for each tier, duplicates, renamed and moved files, removed items, missing files, folders that map by items (both offsets), by name or not at all, and an unknown media type.

## Import and merge rules (E01-S09-T04, final in E07-S09-T03)

Final rules (DNEW drafts of E07-S09-T03; they amend the D076 draft, with D932–D935). E07-S09-T03 tests each scenario; E20-S08-T02 reuses them for phone changes.

### Import modes

Only **merge into the open library** exists (D932). The "New library" mode of the draft isn't built: to restore on a new computer, create a library, add the folders, then import. An import into a library with no items is refused (add the folders first). Package folders are never created.

Each import keeps a report with the library (schema 32, D935): counts, matches by type, items that need review, unmatched items, conflicts, and what else happened (collections, saved searches, embeddings). A new import replaces the last report.

### The import job

1. **Backup.** The library database is backed up first (`CreateLibraryBackupCommand`, `backups/`), always (D931). If the backup can't be made, the import doesn't start and nothing changes.
2. **Pause.** Analysis and embedding work waits until the import ends, and metadata editing is disabled (D933).
3. **Matching** (T02, below).
4. **Merging** the exact matches, then **embeddings**. The job copies the package to the library folder (`imports/last.mfcpkg`), so the Needs-review matches can be merged later, even after a restart or when the original file is gone; the next import or the end of Undo (D931) deletes the copy.
5. **Cancel or failure** before or during merging leaves the library as it was before the import (the automatic merge runs in one write transaction, which a cancel, a failure or a crash rolls back; other library writes wait for it). Undo after the import restores the backup (D931, T04).

### Matching items

1. **Same ID.** A package item whose ID is already in the library is the same item (a package from this library, or phone changes coming back).
2. **The file matching service (E01-S06-T05):** full content hash, then fingerprint plus size, then perceptual hash, then the file name and metadata heuristic. Items the user removed (`Excluded`) are never matched.

| Match | What happens |
|-------|--------------|
| ID, content hash, or fingerprint plus size | Merged automatically by the job. |
| Perceptual hash only, or the heuristic only | **Needs review.** Merged only when the user confirms in the report, one by one or in bulk (D930), with the same rules; a skipped one moves to Unmatched. |
| Several target items match one package item exactly (the file exists twice in the library) | The package item is merged into **each** of them. |
| Several package items match one target item | Merged one after the other, in package ID order. Where they disagree, the rules below apply as for any incoming value, so the second one can be a conflict with the first. |
| No match | **Skipped**, and listed in the report as Unmatched. |

A target item that is gone, or that the user removed since the matching, is skipped and the rest merges (DNEW-8).

A matched target item keeps its own ID, folder, path and file facts. It keeps its status too, except that a Pending item that gets embeddings of the active search model becomes Indexed (DNEW-6). Package IDs of items, runs, keyframes, models and collections are mapped to the target's for the rest of the import.

### Merging a matched item

"Newer" compares the change times of the two sides. A favorite or review status with no change time (never changed on that side, or changed before schema version 2) is older than any time.

A **conflict** leaves the target's value effective and stores the incoming value in the report, where the user picks Yours or Incoming per field, or in bulk (Keep all mine, Take all incoming, Take the newer, D935). Nothing in the library changes for a conflict until the user applies a choice. Taking the incoming value is the user's edit (DNEW-8): it's dated now, doesn't send the item back to Unreviewed, and replaces the value the library has at that moment, also one edited after the import, so the Conflicts tab shows the library's current value. If two choices are about the same field, the one changed last wins.

| Data | Target has nothing | Both sides have it |
|------|--------------------|--------------------|
| **User field value** (written or accepted, including a cleared, empty value) | Incoming value is added, with its origin and update time. A suggestion link is kept only when its run is the active one in the library after the merge. | Equal values: the target's is kept with its date; a form in the other language that only the package has is filled in, without a line in the report (DNEW-11). Different values: **conflict**. |
| **Custom field value** | Incoming value is added, with its update time. | Equal values: nothing changes. Different values: **conflict**, which the report stores with the library's field. It can't be taken once the field or choice was deleted, or the field got another type. |
| **User tags** | Incoming user tag is added. | Union; a tag on both sides keeps the target's, with its date. A tag or tombstone that comes in answers the target's AI suggestion about that tag. |
| **User tag on one side, tombstone (`TagRejection`) for it on the other** | Incoming tag or tombstone is added. An incoming tombstone hides the target's AI and technical tag of that name, as usual. | **Newer action wins:** tag `CreatedAt` against `RejectedAt`. Equal times: **conflict**. The losing tag or tombstone is removed. |
| **Tombstones on both sides** | — | The target's is kept. |
| **AI run** of an analyzer (with its AI values, AI tags and transcript) | Incoming run is added and becomes active, applied as `ApplyRun` does: user values get new-suggestion flags, and the item goes back to Unreviewed if its effective values change. | If the incoming run **completed later** than the target's active run, it's applied the same way and the target's run becomes a previous run (retention prunes as usual). Otherwise it's ignored, also when a run staged in the target completed later or at the same time, so that one still waits for the user. |
| **Same AI run** (same run ID on both sides) | — | Nothing changes, except that a rejection on either side is kept. |
| **Technical metadata and values** | Incoming ones are added (e.g. video facts the target can't read). | The target's own reading is kept. |
| **Favorite** | — | **Newer change wins** (`favorite_changed_at`). Equal times, or no time on either side, with different values: **conflict**. |
| **Review status and outcome** | — | **Newer change wins** (`review_status_changed_at`), status and outcome together. Equal times, or no time on either side, with different values: **conflict**. A merge that changes the item's effective values sends it back to Unreviewed (D021), except when the package's Reviewed status is the newer change and the item now shows exactly the package's effective values and tags (DNEW-9), as after a restore. A review status or outcome this app doesn't know keeps the target's and is counted as skipped. |
| **Keyframes** | Incoming keyframes are added. | The target's are kept. Incoming per-frame embeddings attach to the target keyframe with the same index, and are dropped if there's none. |

The same favorite, review status or tag on both sides keeps the target's change time (DNEW-11).

Not merged: tag suggestions, staged runs, analyzer states and other device-local data (none of it is in the package). The merge stores a Done analyzer state itself for each run it applies and for imported embeddings of the active search model, so nothing that came with the package is analysed again (DNEW-6). Keyframe pictures aren't in the package either: the merger returns the items that got keyframes.

### Models and embeddings

- **Model registrations** match by `FileHash` when both sides have it, otherwise by provider, model name and version. A matched one maps to the target's ID; an unmatched one is added, so the provenance of imported runs stays complete.
- **Embeddings (D934)** are imported only for a model that is **installed** on this device: the active search model, and (when installed but not active) any other. Those of an inactive model only bridge the time until the item has embeddings of the active one: `EmbeddingModelMigration` then removes them, at the latest when the library is next opened. An item that already has embeddings for that model keeps its own, since they come from the local file.
- **Model not installed:** its embeddings aren't imported. Each matched item without an embedding for the active search model is queued for a new embed job with the local model. With no search model installed, nothing is queued, and the items get embeddings once one is installed (the existing "needs a model" state).
- **Active search model:** the target's is kept.
- Vectors from different models are never compared (D067).

### Collections and saved searches

- **Collections** are matched by ID, then by name ignoring case among the children of the same (mapped) parent, since names are unique only among siblings. A target collection that the package also has by ID is never matched by name; a new collection whose name is taken that way is added as "{name} (imported)", then "(imported 2)" and so on (DNEW-10). Unmatched collections are created under their (mapped) parent, with their name and settings, their items in the package's order after the target's own. If the same collection has a different name on each side, the target's name is kept and the report says so. A cover item is taken only when the target collection has no cover, and only if that item was matched.
- **Memberships** are combined (union). Removing an item from a collection, or deleting a collection, doesn't carry over.
- **Saved searches** are matched by ID. New ones are added, with their folder filters mapped to the target's folders (`PackageFolderMap`); a folder that maps to none is dropped from the filter, and so is a collection of the filter that isn't in the library, and the report says so. A "find similar" search keeps only its matched items; when none is left it isn't imported, and the report counts it (DNEW-7). A saved search that differs on each side keeps the target's version, and the report says so. A new saved search whose name another saved search already has is added as "{name} (imported)", then "(imported 2)" and so on.
- **Custom fields** join a field of the library with the same type: by ID, then by name ignoring case, then a field that an earlier import named "{name} (imported)" (D1189, DNEW-488). A library field that the package also has by ID is never matched by name. Two number fields with different units don't join; a missing unit fits any (DNEW-490). Otherwise the field is added after the library's own, as "{name} (imported)" if its name is taken. A joined field keeps the library's name and unit.
  - A definition that breaks the app's rules, from a damaged or hand-made package, is repaired (DNEW-495): a unit is cut to 10 characters, and a field with a character the app doesn't allow, or the name of a built-in field, becomes "{name} (imported)". Choices and texts that break the rules are skipped and counted.
  - The Undo import dialog counts the fields created, deleted or changed since, by a fingerprint of each in the import summary (DNEW-493).
  - Choices are matched by ID, then by name, and missing ones are added at the end. The limits of 50 fields and 200 choices don't apply (DNEW-485).
  - A field that was deleted in the library comes back as a new field. Merging matches from the report later adds only the fields those items have values of.

### Repeat imports

Every rule is idempotent: importing the same package again changes nothing the second time. One rare exception follows from keeping the target's change time (DNEW-11): when several package items match one target item and disagree on a favorite, review status or tag, a repeat import can apply the later of them. A conflict the user didn't resolve is listed again (the new report replaces the old one).

### Merge (E07-S09-T03)

How the rules above are built (`ILibraryPackageMerger`, `ImportPackageStage`, `ResolvePackageImportHandler`).

- **One write transaction.** `MergeAsync` merges all pairs it gets, for an import all of them, in one write transaction, and a cancel, a failure or a crash rolls it back. Other writers wait for it, and readers don't (see `ReadSnapshot` in `docs/library-storage.md`). Pairs run in the order given; a pair whose library item is gone or removed is skipped (DNEW-8).
- **Point of no return.** Right before the commit the merger calls `PackageMergeOptions.Committing`, which the import job maps to `WorkItemContext.BeginFinalStep`. From then on `CancelJobAsync` returns false, so a cancel either rolls the merge back (job Cancelled) or is refused (job Completed, report stored); a pause that late is stored and the job still ends Completed. Stopping a running import is described in `docs/background-processing.md`.
- **Report and package copy.** The import copies the package to `imports/last.mfcpkg.partial`, merges from the copy, and after the commit renames it to `last.mfcpkg` and stores the report in one write (`IPackageImportReportStore.ReplaceAsync`), which also holds the size of the original (`PackageSize`). After the commit nothing is cancelled and the clean-up uses no token, so a late cancel can't lose the report. If the report can't be stored the outcome says the library changed (`ReportNotStored`), the backup stays, and the copy is deleted so it can't pass for the old report's. An app killed between the commit and the report leaves a merged library with no report; the next start fails the job as interrupted and says the package can be imported again (DNEW-16).
- **Backups.** An import makes one backup (D931). A successful import deletes the previous report's backup (DNEW-14) and the backups that killed or unreported imports left, which are listed in `imports/pending-backups.txt` (DNEW-19).
- **AI work** is held apart from the user's pause during the import (DNEW-15), and the merged items that have no embedding of the search model are queued to embed with it, when it is installed.
- **Resolving Needs review matches and conflicts** (T04 calls these): `MergePackageMatchesCommand` merges the chosen pairs from `imports/last.mfcpkg` with `IncludeLibraryData = false` (collections and saved searches were merged by the import), after checking that the copy exists and has the report's `PackageSize`; items that are merged already are left alone, so a repeated choice changes nothing. `ResolvePackageConflictsCommand` with `TakeIncoming` calls `TakeIncomingAsync` first and stores the choice after; a taken conflict isn't taken again. `DecidePackageMatchesCommand` stores Skip or Review again only. Each returns a `PackageResolveResult`: the copy is missing or isn't the report's, a library item is gone (nothing is merged), an import is unfinished, or the choice couldn't be stored after the library changed (`DecisionNotStored`; choosing again is harmless).
- **Confirmed matches merge in parts (MFC-1202).** `MergePackageMatchesCommand` calls `MergeAsync` once per about 200 pairs. Each call is one write transaction that also stores the decisions in the report (`PackageMergeOptions.Decision`), so a merged item is never listed as open. A cancel, a failure or closing the library keeps the finished parts, and other writes get their turn between two parts. All pairs of a package item are in one part, and so are all package items of one library item (`PackageMergeParts`). While it runs, the merge is registered as `LibraryWorkKind.ImportMerge`: a library switch asks first and then stops it, and quitting stops it.
- **Keyframe pictures.** The package has the keyframes' times, not their pictures. An imported keyframe shows as a tile with a time and no picture until a separate background stage makes the pictures (MFC-1189, DNEW-18); the imported rows and IDs don't change. The merge result lists the items that got keyframes (`ItemsWithNewKeyframes`).
- **Speed** (DNEW-17): about linear, no optimisation for 1.8.0. On the developer machine, with no embeddings, keyframes or transcripts, matching takes 2.3–2.7 s for 10,000 items and 29–57 s for 100,000, and merging 85 % of them 14–17 s and 158–244 s.

## Model gaps (E01-S09 acceptance criterion 2)

Checked against `src/MediaFileClassifier.Domain` on `develop` (E01-S02, MFC-56). The Domain code isn't changed by this Story. Agreed handling: the small fields are added in a follow-up sub-task after MFC-19 (E01-S03) merges; G3 and G4 come with the Stories that use them. G1 is filled by MFC-974 (E01-S02-T10).

| # | Gap | Needed for | Handling |
|---|-----|------------|----------|
| G1 | `MediaItem` has no `FavoriteChangedAt` or `ReviewStatusChangedAt`. `SetFavorite`, `MarkReviewed` and `MarkUnreviewed` take no time. | "Newer change wins" for favorites and review status | **Filled** by MFC-974 (E01-S02-T10): nullable `FavoriteChangedAt` and `ReviewStatusChangedAt`, set by a `now` parameter on those methods only when the value changes; library schema version 2 adds the columns. Null means the user never changed it. |
| G2 | `IndexedFolder` has no machine-independent name: `DisplayPath` and `PlatformHandle` are both absolute. | Showing package folders on the target | No change needed: the writer derives the label from the last segment of `DisplayPath`. An explicit folder name can be added later if the user should be able to rename folders. |
| G3 | Nowhere to store import conflicts, or the user's choices about them. | The conflict rule, and repeat imports | E07-S09 (import report and undo) adds a table. Not needed in the MVP schema. |
| G4 | No change tracking: no per-item modified date, and no record of earlier imports and exports (`package_id`, peer library, date). | Changes-only export from the phone (E20-S08-T01) | E20-S08 adds it. Needed only on the phone side, Later. |

**Not gaps:** IDs (D066), relative paths, the three hashes, provenance (`RunReference`, origins, update and rejection dates), tag tombstones, run rejection dates, model registrations with file hash, embeddings per model and keyframe, collections with `AddedAt`, saved searches and `Library.Id` are all in the model. Collection renames and removals don't need tracking, because memberships are merged as a union.

## Flat export: CSV and JSON (E07-S08-T03, D927)

Not a package and not importable. One row (CSV) or object (JSON) per item that isn't excluded, for the scope chosen in the export dialog. The values are the effective ones the app shows: the user's edit first, then the AI result.

- **Columns:** `id`, `file_name`, `relative_path`, `folder` (the folder's last name), `media_type`, `size_bytes`, `created_at`, `modified_at` (UTC), `favorite`, `reviewed`, `review_outcome`, `width`, `height`, `duration_seconds`, `date_taken`, `camera`, one column per descriptive field except the transcript (`title`, `description`, `ocr_text`, `objects`, …), `has_transcript`, `tags`, `collections`. No absolute path appears.
- **Custom fields:** every field of the library, in its order. CSV has a column per field with its name; JSON has one object `customFields` with the values by name. Ratings are 1 to 5, dates `2026-12-24`, numbers have a dot and are typed in JSON.
- **CSV:** UTF-8 with a byte order mark (so spreadsheets read it as UTF-8), comma separator, CRLF lines, quotes only where needed. List values (objects, tags, collections) are joined with `; `. Booleans are `yes` / `no`. A cell is cut at 32,000 characters (spreadsheets silently cut at 32,767). Text starting with `=`, `+`, `-` or `@` gets a leading apostrophe so a spreadsheet doesn't run it as a formula.
- **JSON:** UTF-8 without a byte order mark, an indented array of objects with the same keys. Lists are arrays, booleans and numbers are typed, missing values are `null`, dates are ISO 8601.
