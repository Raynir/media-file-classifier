using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;

/// <summary>
/// The backups made by imports that never stored a report (D931, DNEW-19): a killed import, or one whose report couldn't be
/// stored, leaves its backup, so its name is written down when the backup is made and struck out when the import ends with
/// the backup deleted or kept as the report's. The next successful import deletes the ones still listed. The record is
/// treated as untrusted: only a bare file name of the kind the app writes into <c>backups/</c> is ever deleted, and a damaged
/// record deletes nothing and fails nothing.
/// </summary>
/// <param name="layout">The library's folders.</param>
/// <param name="logger">Logger.</param>
internal sealed class PendingImportBackups(LibraryLayout layout, ILogger logger)
{
    /// <summary>
    /// Writes a backup's name down.
    /// </summary>
    /// <param name="backupPath">The backup's path.</param>
    public void Add(string backupPath) => Change(names => names.Add(Path.GetFileName(backupPath)));

    /// <summary>
    /// Strikes a backup out: it was deleted, or it belongs to a stored report now.
    /// </summary>
    /// <param name="backupPath">The backup's path.</param>
    public void Remove(string backupPath) => Change(names => names.RemoveAll(name => IsSame(name, Path.GetFileName(backupPath))));

    /// <summary>
    /// Deletes the listed backups except one, and strikes out those that are gone.
    /// </summary>
    /// <param name="keep">The backup of the import that just ended, which a report names.</param>
    public void DeleteAllExcept(string keep) =>
        Change(names =>
        {
            names.RemoveAll(name => IsSame(name, keep));
            names.RemoveAll(name => !IsDeletable(name) || TryDelete(Path.Combine(layout.BackupsDirectory, name)));
        });

    /// <summary>
    /// Checks whether a backup is listed.
    /// </summary>
    /// <param name="backupPath">The backup.</param>
    /// <returns><c>true</c> if an import made it and didn't end properly.</returns>
    public bool Contains(string backupPath)
    {
        try
        {
            return Read().Exists(name => IsSame(name, Path.GetFileName(backupPath)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsSame(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool IsDeletable(string name) => Path.GetFileName(name) == name && LibraryLayout.IsBackupFileName(name);

    private void Change(Action<List<string>> change)
    {
        try
        {
            var names = Read();
            var before = names.ToList();
            change(names);
            if (names.SequenceEqual(before))
            {
                return;
            }

            if (names.Count == 0)
            {
                File.Delete(layout.PendingImportBackupsPath);
            }
            else
            {
                // Written aside and renamed, so a kill in the middle can't leave a half-written record.
                Directory.CreateDirectory(layout.ImportsDirectory);
                var partial = layout.PendingImportBackupsPath + ".partial";
                File.WriteAllLines(partial, names);
                File.Move(partial, layout.PendingImportBackupsPath, overwrite: true);
            }
        }
#pragma warning disable CA1031 // Best effort: a damaged record must never fail an import.
        catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            logger.LogWarning(exception, "Couldn't update the record of import backups {Path}", layout.PendingImportBackupsPath);
        }
    }

    // Lines that aren't a backup name are dropped, which is also how a damaged record heals.
    private List<string> Read()
    {
        try
        {
            return [.. File.ReadAllLines(layout.PendingImportBackupsPath)
                .Select(line => line.Trim())
                .Where(IsDeletable)
                .Distinct(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
    }

    // True when the backup is gone.
    private bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Couldn't delete the backup of an earlier import {Path}", path);
            return false;
        }
    }
}
