using Microsoft.Data.Sqlite;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

/// <summary>
/// Upgrades a package from one MAJOR format to the next (D075, <c>docs/library-package-format.md</c> "Reading
/// rules"). Each MAJOR bump ships a step from the previous MAJOR; the reader runs them one at a time (1→2→3) on a copy.
/// </summary>
internal interface IPackageUpgradeStep
{
    /// <summary>
    /// Gets the MAJOR format this step reads. It leaves the package in format <c>FromMajor + 1</c>.0; the reader
    /// writes the new <c>format_version</c> to the manifest.
    /// </summary>
    int FromMajor { get; }

    /// <summary>
    /// Changes the tables and encodings of the copy. Every command runs in <paramref name="transaction"/>.
    /// </summary>
    /// <param name="connection">A read-write connection to the copy.</param>
    /// <param name="transaction">The step's transaction; the reader commits it.</param>
    void Upgrade(SqliteConnection connection, SqliteTransaction transaction);
}

/// <summary>
/// The upgrade steps this app ships. Format 1.0 is the first (E07-S08), so there are none yet: a package of a MAJOR
/// before 1 is "no longer supported". Dropping a step drops support for that format and needs a decision.
/// </summary>
internal static class PackageUpgradeSteps
{
    /// <summary>
    /// Gets every step, by <see cref="IPackageUpgradeStep.FromMajor"/>.
    /// </summary>
    public static IReadOnlyList<IPackageUpgradeStep> All { get; } = [];
}
