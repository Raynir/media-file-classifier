# Library backup format

A library backup the user or the schedule makes is one `.mfcbackup` file (D1013, MFC-362). The copies the app makes itself, before a schema update or a metadata import, stay plain `library-v<N>-<time>.db` files in the library's `backups/` folder; see [library-storage.md](library-storage.md). To move metadata to another library, use a [library package](library-package-format.md) instead.

## Contents

The file is a ZIP archive (ZIP64 when it's large). Every entry is stored without compression: the AI embeddings hardly shrink, and the size and progress are known in advance. A reader must accept compressed entries, except for the info part.

| Entry, in this order | What it is |
|---|---|
| `info.json` | The info part. Always the first entry, stored, with its size in the local header. |
| `library.db` | The database: a `VACUUM INTO` copy in rollback-journal mode, without unfinished `package.import` and `package.export` jobs. |
| `covers/<32 hex>.webp` | Custom collection covers. |
| `search-images/<32 hex>.webp` | Pictures of the image searches in the search history. |
| `thumbnails/<2 hex>/…` | Thumbnails and keyframe pictures, when chosen. |
| `checksums.sha256` | One `<sha-256>  <entry>` line for every other entry, as `sha256sum` writes them. Always the last entry. |

Entry times are in UTC. Unpacked files get them back, because a thumbnail older than its picture is out of date.

The paths are those of a library folder, so the unpacked files are one. Not included: the user's photos and videos, API keys, AI models, app settings, the copy of the last imported package (`imports/`), the app's own copies (`backups/`) and temporary files.

### Info part

UTF-8 JSON, at most 64 KB:

| Key | Value |
|---|---|
| `format` | `mfcbackup` |
| `formatVersion` | `1` |
| `libraryId` | The library's ID (UUID). It says which library the backup is of (D1015), whatever the file is called. |
| `libraryName` | The name when the backup was made. |
| `createdAt` | ISO 8601 with the local offset. |
| `appVersion` | The version of the app that made it. |
| `schemaVersion` | The database's schema version. |
| `itemCount` | Items, without the removed ones. |
| `databaseBytes` | Size of `library.db`. |
| `automatic` | `true` when the schedule made it. Only such backups may be deleted by the app (D1019). |
| `thumbnails` | `true` when the backup includes the thumbnails. |

Readers ignore keys and entries they don't know. A change that older versions can't read raises `formatVersion`, and the keys above keep their meaning, so an older app can still list the file.

## Reading

`ILibraryBackupFiles` (`Infrastructure.DataAccess/LibraryBackups`):

- **`ListAsync` and `ReadInfoAsync`** read only the start of the file and its last 22 bytes. A backup with thumbnails has hundreds of thousands of entries, and opening it as an archive reads all their names.
- **`CheckAsync`** reads every entry and compares it with its checksum. .NET doesn't check the ZIP's own CRCs. An entry without a checksum, or a checksum without an entry, means the file is damaged.
- **`ExtractAsync`** does the same while unpacking. It writes only names a library folder can hold, so a prepared file can't write anywhere else.

| State | When |
|---|---|
| `Ok` | A backup this version can read. An older schema is updated when the restored library opens. |
| `NotABackup` | Not a ZIP archive, or one that doesn't start with the info part. |
| `Damaged` | Cut short, changed, or with an info part that can't be read. |
| `NewerVersion` | A newer `formatVersion` or `schemaVersion`. |

## Writing

`BackUpLibraryCommand` runs in the caller's task, not as a processing job, so pausing the processing doesn't stop it. One backup of a library runs at a time.

1. The folder is created, and temporary files a killed backup of the same library left there are deleted.
2. The covers and search pictures are opened. One the user replaces while the database is copied stays readable, so the backup has the pictures its database names.
3. The free space is checked, then the database is copied. A backup needs room for two copies of the database, because the copy is packed from a file next to the backup, plus the pictures.
4. The parts are packed into the temporary file.
5. The database copy gets an integrity check, and the packed parts are read back and compared with their checksums.
6. The file is written to disk and renamed to `<library name> <yyyy-MM-dd HHmm>[ auto].mfcbackup`, with ` (2)` and so on when the name is taken.

The temporary files are `mfcbackup-<library id>-<32 hex>.partial` and `….db.partial`. A failed or cancelled backup deletes them, and no `.mfcbackup` file exists before the last step.

**Progress:** SQLite doesn't report any for `VACUUM INTO`, so it's estimated from the size of the growing copy. Packing counts bytes. Checking has no fraction.

**Closing the library** while its database is copied cancels the backup, and waits until the copy has let go of the database.

**Failures:** a full drive (with the missing bytes when they are known), a folder that isn't there (also when its drive is removed during the backup), a folder the app can't write to, and a failed check. A thumbnail or picture that can't be read is left out and logged.

**Restoring** a backup, in place or as a new library, is in [library-storage.md](library-storage.md#restoring-a-library-mfc-365). Thumbnails that the library still has aren't unpacked.

Deleting a library never deletes `.mfcbackup` files, even those in its own folder: `LibraryFiles` doesn't list them.
