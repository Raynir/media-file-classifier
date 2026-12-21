using System.Globalization;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Keys = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.LibraryPackageFormat.ManifestKeys;
using T = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.LibraryPackageFormat.Tables;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

/// <summary>
/// Opens packages for import (E07-S09-T01, D075). A package of the current MAJOR is read in place, read-only. An older
/// MAJOR with upgrade steps is copied to the app's cache folder, upgraded there one MAJOR at a time and validated
/// again; the user's file is never changed. A newer MAJOR, an older one without steps, and an invalid package are
/// refused with the validator's problem.
/// </summary>
internal sealed partial class LibraryPackageReader : ILibraryPackageReader
{
    /// <summary>
    /// The folder under <see cref="IAppPaths.CacheDirectory"/> that holds upgrade copies.
    /// </summary>
    internal const string CopyFolderName = "package-import";

    private const int CopyBufferSize = 1 << 20;

    private readonly ILibraryPackageValidator validator;
    private readonly IAppPaths paths;
    private readonly ILogger<LibraryPackageReader> logger;
    private readonly Dictionary<int, IPackageUpgradeStep> steps;
    private readonly HashSet<string> liveCopies = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock gate = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryPackageReader"/> class with the steps this app ships.
    /// </summary>
    /// <param name="validator">Validates the package and an upgraded copy.</param>
    /// <param name="paths">Gives the cache folder for upgrade copies.</param>
    /// <param name="logger">Logger.</param>
    public LibraryPackageReader(ILibraryPackageValidator validator, IAppPaths paths, ILogger<LibraryPackageReader> logger)
        : this(validator, paths, logger, PackageUpgradeSteps.All)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryPackageReader"/> class with given steps, for tests.
    /// </summary>
    /// <param name="validator">Validates the package and an upgraded copy.</param>
    /// <param name="paths">Gives the cache folder for upgrade copies.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="steps">The upgrade steps, at most one per MAJOR, each before the current MAJOR.</param>
    internal LibraryPackageReader(ILibraryPackageValidator validator, IAppPaths paths, ILogger<LibraryPackageReader> logger, IEnumerable<IPackageUpgradeStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);

        this.validator = validator;
        this.paths = paths;
        this.logger = logger;
        this.steps = [];
        foreach (var step in steps)
        {
            if (step.FromMajor >= LibraryPackageFormat.CurrentVersion.Major || !this.steps.TryAdd(step.FromMajor, step))
            {
                throw new ArgumentException($"The upgrade step from {step.FromMajor} is a duplicate or not before {LibraryPackageFormat.CurrentVersion.Major}.", nameof(steps));
            }
        }
    }

    /// <summary>
    /// Gets the folder of upgrade copies.
    /// </summary>
    internal string CopyFolder => Path.Combine(paths.CacheDirectory, CopyFolderName);

    /// <inheritdoc />
    public async Task<LibraryPackageOpenResult> OpenAsync(string packagePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);

        var path = Path.GetFullPath(packagePath);
        var validation = await validator.ValidateAsync(path, cancellationToken).ConfigureAwait(false);
        if (validation.IsValid)
        {
            var manifest = validation.Manifest!;
            LogOpened(manifest.PackageId, manifest.FormatVersion.ToString(), manifest.ItemCount);
            return LibraryPackageOpenResult.Opened(new OpenedLibraryPackage(path, path, validation, manifest.FormatVersion, null));
        }

        if (validation.FirstProblem?.Kind == LibraryPackageProblemKind.UnsupportedOlderFormat
            && validation.FormatVersion is { } source
            && Chain(source.Major) is { } chain)
        {
            return await UpgradeAsync(path, validation, source, chain, cancellationToken).ConfigureAwait(false);
        }

        return Refuse(validation);
    }

    private static void RunSteps(string copy, PackageFormatVersion source, IReadOnlyList<IPackageUpgradeStep> chain, CancellationToken cancellationToken)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = copy,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false, // The copy is deleted after the import; don't keep it open.
        }.ToString());
        connection.Open();
        var major = source.Major;
        foreach (var step in chain)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var transaction = connection.BeginTransaction();
            step.Upgrade(connection, transaction);
            major++;
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = $"UPDATE {T.Manifest} SET value = $version WHERE key = '{Keys.FormatVersion}';";
                command.Parameters.AddWithValue("$version", new PackageFormatVersion(major, 0).ToString());
                command.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    private List<IPackageUpgradeStep>? Chain(int fromMajor)
    {
        var chain = new List<IPackageUpgradeStep>();
        for (var major = fromMajor; major < LibraryPackageFormat.CurrentVersion.Major; major++)
        {
            if (!steps.TryGetValue(major, out var step))
            {
                return null;
            }

            chain.Add(step);
        }

        return chain;
    }

    private async Task<LibraryPackageOpenResult> UpgradeAsync(
        string path, LibraryPackageValidation validation, PackageFormatVersion source, IReadOnlyList<IPackageUpgradeStep> chain, CancellationToken cancellationToken)
    {
        var folder = CopyFolder;
        Directory.CreateDirectory(folder);
        DeleteLeftovers(folder);
        var copy = Path.Combine(folder, Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + LibraryPackageFormat.Extension);
        lock (gate)
        {
            liveCopies.Add(copy);
        }

        var kept = false;
        try
        {
            FileStream original;
            try
            {
                original = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, CopyBufferSize, useAsync: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return Refuse(new LibraryPackageValidation(validation.Manifest, [new(LibraryPackageProblemKind.Unreadable, exception.Message)])
                {
                    FormatVersion = source,
                });
            }

            await using (original.ConfigureAwait(false))
            {
                var target = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true);
                await using (target.ConfigureAwait(false))
                {
                    await original.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
                }
            }

            try
            {
                await Task.Run(() => RunSteps(copy, source, chain, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
            catch (SqliteException exception)
            {
                return Refuse(new LibraryPackageValidation(validation.Manifest, [new(LibraryPackageProblemKind.Damaged, $"Upgrading format {source} failed: {exception.Message}")])
                {
                    FormatVersion = source,
                });
            }

            var upgraded = await validator.ValidateAsync(copy, cancellationToken).ConfigureAwait(false);
            if (!upgraded.IsValid)
            {
                return Refuse(upgraded);
            }

            var manifest = upgraded.Manifest!;
            LogUpgraded(manifest.PackageId, source.ToString(), manifest.FormatVersion.ToString(), manifest.ItemCount);
            kept = true;
            return LibraryPackageOpenResult.Opened(new OpenedLibraryPackage(path, copy, upgraded, source, () => Release(copy)));
        }
        finally
        {
            if (!kept)
            {
                Release(copy);
            }
        }
    }

    private LibraryPackageOpenResult Refuse(LibraryPackageValidation validation)
    {
        var problem = validation.FirstProblem!;
        LogRefused(problem.Kind, validation.FormatVersion?.ToString(), problem.Detail);
        return LibraryPackageOpenResult.Refused(validation);
    }

    /// <summary>
    /// Deletes what an earlier run left in the copy folder (a crash, or a copy that couldn't be deleted), except the
    /// copies of packages that are open now.
    /// </summary>
    private void DeleteLeftovers(string folder)
    {
        string[] live;
        lock (gate)
        {
            live = [.. liveCopies];
        }

        foreach (var file in Directory.EnumerateFiles(folder))
        {
            // A copy's SQLite companions (-journal) start with its name.
            if (live.Any(copy => file.StartsWith(copy, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            TryDelete(file);
        }
    }

    private void Release(string copy)
    {
        TryDelete(copy);
        TryDelete(copy + "-journal");
        lock (gate)
        {
            liveCopies.Remove(copy);
        }
    }

    private void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The next open deletes it.
            LogNotDeleted(exception, file);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Opened library package {PackageId} of format {Format} with {Items} items")]
    private partial void LogOpened(Guid packageId, string format, int items);

    [LoggerMessage(Level = LogLevel.Information, Message = "Upgraded library package {PackageId} from format {From} to {To} on a copy; {Items} items")]
    private partial void LogUpgraded(Guid packageId, string from, string to, int items);

    [LoggerMessage(Level = LogLevel.Information, Message = "Refused a library package of format {Format}: {Kind}, {Detail}")]
    private partial void LogRefused(LibraryPackageProblemKind kind, string? format, string detail);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't delete the package copy {Path}")]
    private partial void LogNotDeleted(Exception exception, string path);
}
