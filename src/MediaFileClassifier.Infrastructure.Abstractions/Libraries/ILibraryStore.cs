namespace MediaFileClassifier.Infrastructure.Abstractions.Libraries;

/// <summary>
/// Creates and opens libraries (E01-S03).
/// </summary>
public interface ILibraryStore
{
    /// <summary>
    /// Creates the library folder <c>&lt;parent&gt;\&lt;name&gt;.mfc</c> with its database at the latest schema and
    /// its thumbnail cache, then opens it.
    /// </summary>
    /// <param name="parentDirectory">Folder the library folder goes in.</param>
    /// <param name="name">Library name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The open library. The caller disposes it to close the library.</returns>
    /// <exception cref="LibraryOpenException">The folder already exists.</exception>
    Task<IOpenLibrary> CreateAsync(string parentDirectory, string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens a library. An older schema is migrated after the database is backed up.
    /// </summary>
    /// <param name="libraryDirectory">The <c>&lt;name&gt;.mfc</c> folder.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The open library. The caller disposes it to close the library.</returns>
    /// <exception cref="LibraryOpenException">The library is missing, in use, or newer than the app.</exception>
    Task<IOpenLibrary> OpenAsync(string libraryDirectory, CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens a library, reporting when a schema migration starts, so the UI can show its progress (E02-S02-T05).
    /// </summary>
    /// <param name="libraryDirectory">The <c>&lt;name&gt;.mfc</c> folder.</param>
    /// <param name="progress">Receives <see cref="LibraryOpenStage"/> changes, or <c>null</c>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The open library. The caller disposes it to close the library.</returns>
    /// <exception cref="LibraryOpenException">The library is missing, in use, newer than the app, or its migration failed.</exception>
    Task<IOpenLibrary> OpenAsync(string libraryDirectory, IProgress<LibraryOpenStage>? progress, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads which library a folder holds, without opening it: no lock is taken and nothing is migrated, so it works for
    /// an open library and for one of a newer version too. Runs in the background; cancelling stops the wait at once,
    /// also while an unreachable drive doesn't answer.
    /// </summary>
    /// <param name="libraryDirectory">The <c>&lt;name&gt;.mfc</c> folder.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The library's ID and name.</returns>
    /// <exception cref="LibraryOpenException">The folder is missing or isn't a library.</exception>
    /// <exception cref="IOException">The database couldn't be read.</exception>
    Task<LibraryIdentity> ReadIdentityAsync(string libraryDirectory, CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts a database backup back in place of a library's database, after a failed migration.
    /// </summary>
    /// <param name="libraryDirectory">The <c>&lt;name&gt;.mfc</c> folder.</param>
    /// <param name="backupPath">The backup, from <see cref="LibraryOpenException.BackupPath"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the backup is restored.</returns>
    /// <exception cref="LibraryOpenException">The library is in use.</exception>
    Task RestoreBackupAsync(string libraryDirectory, string backupPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the schema-migration backups of a library, newest first (E02-S06-T03). The damaged databases kept by
    /// <see cref="ReplaceDamagedDatabaseAsync"/> aren't listed.
    /// </summary>
    /// <param name="libraryDirectory">The <c>&lt;name&gt;.mfc</c> folder.</param>
    /// <returns>The backups; empty when there are none.</returns>
    IReadOnlyList<LibraryBackup> GetBackups(string libraryDirectory);

    /// <summary>
    /// Removes the unfinished jobs of a type, with their work, from a database file that isn't open: a backup made while
    /// such a job runs must not bring the job back when it is restored.
    /// </summary>
    /// <param name="databasePath">The database file.</param>
    /// <param name="jobType">The job type.</param>
    /// <param name="cancellationToken">Cancels the removal.</param>
    /// <returns>A task that completes when the jobs are removed.</returns>
    Task RemoveUnfinishedJobsAsync(string databasePath, string jobType, CancellationToken cancellationToken = default);

    /// <summary>
    /// Renames the database an undone import replaced, which a restore keeps as a damaged one, so it is told apart from
    /// those and can be deleted after a while.
    /// </summary>
    /// <param name="damagedPath">The kept database, from <see cref="ReplaceDamagedDatabaseAsync"/>.</param>
    /// <returns>Its new path.</returns>
    string KeepAsReplaced(string damagedPath);

    /// <summary>
    /// Makes the path for a new backup of a library's database in its <c>backups/</c> folder, named like the backups
    /// taken before a migration (<c>library-v&lt;N&gt;-&lt;time&gt;.db</c>), so <see cref="GetBackups"/> lists it. Creates the
    /// folder; the file isn't made.
    /// </summary>
    /// <param name="libraryDirectory">The library folder.</param>
    /// <param name="schemaVersion">The schema version of the database to back up.</param>
    /// <returns>The backup to make: its path, which doesn't exist yet, and the time in its name.</returns>
    /// <exception cref="IOException">The folder couldn't be made, or a backup of this name exists.</exception>
    LibraryBackup CreateBackupPath(string libraryDirectory, int schemaVersion);

    /// <summary>
    /// Says why writing a file of a library failed, e.g. a backup.
    /// </summary>
    /// <param name="exception">What the write threw.</param>
    /// <returns>The cause, or <see cref="LibraryWriteProblem.Other"/> when it isn't one the user can fix.</returns>
    LibraryWriteProblem GetWriteProblem(Exception exception);

    /// <summary>
    /// Runs the integrity check on a backup, read-only, without opening it as a library.
    /// </summary>
    /// <param name="backupPath">The backup.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result; a file SQLite can't read is a problem, not an exception.</returns>
    Task<IntegrityCheckResult> CheckBackupAsync(string backupPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts a backup in place of a damaged database and keeps the damaged one (with its WAL file) in
    /// <c>backups/library-damaged-&lt;time&gt;.db</c> (E02-S06-T03). The library must be closed. When a step fails,
    /// the files are put back as they were.
    /// </summary>
    /// <param name="libraryDirectory">The <c>&lt;name&gt;.mfc</c> folder.</param>
    /// <param name="backupPath">The backup, from <see cref="GetBackups"/>.</param>
    /// <param name="cancellationToken">Cancellation token; it's only checked before any file is touched.</param>
    /// <returns>The path the damaged database was moved to.</returns>
    /// <exception cref="LibraryOpenException">The library is in use.</exception>
    Task<string> ReplaceDamagedDatabaseAsync(string libraryDirectory, string backupPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Undoes <see cref="ReplaceDamagedDatabaseAsync"/> when the restored library couldn't be opened: the kept database
    /// (and its WAL file) goes back in place. The library must be closed.
    /// </summary>
    /// <param name="libraryDirectory">The <c>&lt;name&gt;.mfc</c> folder.</param>
    /// <param name="damagedPath">The path <see cref="ReplaceDamagedDatabaseAsync"/> returned.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the database is back.</returns>
    /// <exception cref="LibraryOpenException">The library is in use.</exception>
    Task PutBackDamagedDatabaseAsync(string libraryDirectory, string damagedPath, CancellationToken cancellationToken = default);
}

/// <summary>
/// What opening a library is doing.
/// </summary>
public enum LibraryOpenStage
{
    /// <summary>
    /// Backing up the database and updating it to the current schema.
    /// </summary>
    Migrating,
}
