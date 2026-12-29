using System.Globalization;
using System.Text.Json;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using Microsoft.Data.Sqlite;
using Keys = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.LibraryPackageFormat.ManifestKeys;
using T = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.LibraryPackageFormat.Tables;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

/// <summary>
/// Validates a library package read-only (E01-S09 reading rules): a SQLite file with the package's
/// <c>application_id</c> and a manifest, a format this app reads, every table of the format, an intact file, no broken
/// references, and the manifest's item count. It stops at the first problem that makes the rest meaningless.
/// </summary>
internal sealed class LibraryPackageValidator : ILibraryPackageValidator
{
    /// <summary>
    /// The most broken references described one by one; the rest are counted.
    /// </summary>
    internal const int MaxReferenceDetails = 10;

    /// <summary>
    /// <c>SQLITE_CORRUPT</c>.
    /// </summary>
    private const int SqliteCorrupt = 11;

    /// <summary>
    /// <c>SQLITE_NOTADB</c>.
    /// </summary>
    private const int SqliteNotADatabase = 26;

    /// <summary>
    /// The tables every 1.x package has.
    /// </summary>
    internal static readonly IReadOnlyList<string> RequiredTables =
    [
        T.Manifest, T.Library, T.Folders, T.Items, T.TechnicalMetadata, T.TechnicalFieldValues, T.Keyframes,
        T.ModelRegistrations, T.AnalysisRuns, T.AiFieldValues, T.UserFieldValues, T.TagAssignments, T.TagRejections,
        T.Transcripts, T.TranscriptSegments, T.Collections, T.CollectionMemberships, T.SavedSearches, T.Embeddings,
    ];

    /// <summary>
    /// The tables a package has from format 1.1 on.
    /// </summary>
    internal static readonly IReadOnlyList<string> CustomFieldTables = [T.CustomFields, T.CustomFieldChoices, T.CustomFieldValues];

    /// <inheritdoc />
    public Task<LibraryPackageValidation> ValidateAsync(string packagePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);

        // SQLite runs synchronously; keep the caller's thread free.
        return Task.Run(() => Validate(packagePath, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Reads and parses a package's manifest values.
    /// </summary>
    /// <param name="values">The manifest's keys and values.</param>
    /// <param name="problems">Receives what doesn't parse.</param>
    /// <returns>The manifest, or <see langword="null"/> when a required value is missing or doesn't parse.</returns>
    internal static LibraryPackageManifest? ParseManifest(IReadOnlyDictionary<string, string> values, List<LibraryPackageProblem> problems)
    {
        var missing = Keys.Required.Where(key => !values.ContainsKey(key)).ToList();
        if (missing.Count > 0)
        {
            problems.Add(new(LibraryPackageProblemKind.InvalidManifest, $"The manifest lacks {string.Join(", ", missing)}."));
            return null;
        }

        var bad = new List<string>();
        _ = PackageFormatVersion.TryParse(values[Keys.FormatVersion], out var version) || Bad(Keys.FormatVersion);
        _ = Guid.TryParse(values[Keys.PackageId], out var packageId) || Bad(Keys.PackageId);
        _ = DateTimeOffset.TryParseExact(values[Keys.CreatedAt], "o", CultureInfo.InvariantCulture, DateTimeStyles.None, out var createdAt) || Bad(Keys.CreatedAt);
        _ = Guid.TryParse(values[Keys.SourceLibraryId], out var libraryId) || Bad(Keys.SourceLibraryId);
        _ = int.TryParse(values[Keys.SourceSchemaVersion], NumberStyles.None, CultureInfo.InvariantCulture, out var schema) || Bad(Keys.SourceSchemaVersion);
        _ = int.TryParse(values[Keys.ItemCount], NumberStyles.None, CultureInfo.InvariantCulture, out var itemCount) || Bad(Keys.ItemCount);
        var scope = LibraryPackageOptions.FromManifestValue(values[Keys.Scope]);
        _ = scope is not null || Bad(Keys.Scope);
        var models = ParseModels(values[Keys.EmbeddingModels]);
        _ = models is not null || Bad(Keys.EmbeddingModels);
        if (bad.Count > 0)
        {
            problems.Add(new(LibraryPackageProblemKind.InvalidManifest, $"The manifest values of {string.Join(", ", bad)} aren't valid."));
            return null;
        }

        return new LibraryPackageManifest(
            version,
            packageId,
            createdAt,
            values[Keys.AppVersion],
            values[Keys.AppPlatform],
            libraryId,
            schema,
            scope!.Value,
            models!,
            itemCount,
            values);

        bool Bad(string key)
        {
            bad.Add(key);
            return false;
        }
    }

    private static List<Guid>? ParseModels(string json)
    {
        try
        {
            var ids = JsonSerializer.Deserialize(json, DataAccessJsonContext.Default.StringArray);
            if (ids is null)
            {
                return null;
            }

            var models = new List<Guid>();
            foreach (var id in ids)
            {
                if (!Guid.TryParse(id, out var model))
                {
                    return null;
                }

                models.Add(model);
            }

            return models;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static LibraryPackageValidation Validate(string path, CancellationToken cancellationToken)
    {
        var state = new ValidationState();
        if (!File.Exists(path))
        {
            state.Problems.Add(new(LibraryPackageProblemKind.Unreadable, "The file doesn't exist or can't be accessed."));
            return state.Result();
        }

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false, // Don't keep the user's file open after the check.
        }.ToString());
        try
        {
            Validate(connection, state, cancellationToken);
        }
        catch (SqliteException exception)
        {
            // What SQLite reports while reading decides the state the user sees (design E07-S09 2.1): garbage before the
            // header is read means another kind of file; garbage after it, a damaged package; anything else (locked,
            // gone, no access, I/O error) a file that may read on another try.
            state.Problems.Add(exception.SqliteErrorCode switch
            {
                SqliteNotADatabase when !state.HeaderRead => new(LibraryPackageProblemKind.NotAPackage, $"The file isn't a SQLite database: {exception.Message}"),
                SqliteNotADatabase or SqliteCorrupt => new(LibraryPackageProblemKind.Damaged, exception.Message),
                _ => new(LibraryPackageProblemKind.Unreadable, exception.Message),
            });
        }

        return state.Result();
    }

    private static void Validate(SqliteConnection connection, ValidationState state, CancellationToken cancellationToken)
    {
        var problems = state.Problems;
        connection.Open();
        if (Convert.ToInt64(Scalar(connection, "PRAGMA application_id;"), CultureInfo.InvariantCulture) != LibraryPackageFormat.ApplicationId)
        {
            problems.Add(new(LibraryPackageProblemKind.NotAPackage, "The file's application_id isn't a library package's."));
            return;
        }

        state.HeaderRead = true;
        var tables = Tables(connection);
        if (!tables.Contains(T.Manifest))
        {
            problems.Add(new(LibraryPackageProblemKind.NotAPackage, "The file has no manifest."));
            return;
        }

        var values = ReadManifest(connection);
        if (values.TryGetValue(Keys.FormatVersion, out var text) && PackageFormatVersion.TryParse(text, out var version))
        {
            state.FormatVersion = version;
            if (version.Major != LibraryPackageFormat.CurrentVersion.Major)
            {
                // Nothing else is read in a format this app doesn't know; the manifest, if it parses, names the writer.
                // The reader upgrades an older major it has steps for (D075) and validates the upgraded copy again.
                state.Manifest = ParseManifest(values, []);
                problems.Add(version.Major > LibraryPackageFormat.CurrentVersion.Major
                    ? new(LibraryPackageProblemKind.NewerFormat, $"Format {version} is newer than {LibraryPackageFormat.CurrentVersion.Major}.x.")
                    : new(LibraryPackageProblemKind.UnsupportedOlderFormat, $"Format {version} is no longer read."));
                return;
            }
        }

        var parsed = state.Manifest = ParseManifest(values, problems);
        var required = state.FormatVersion is { Minor: >= 1 } ? RequiredTables.Concat(CustomFieldTables) : RequiredTables;
        var missing = required.Where(table => !tables.Contains(table)).ToList();
        if (missing.Count > 0)
        {
            problems.Add(new(LibraryPackageProblemKind.MissingTable, $"The package lacks the tables {string.Join(", ", missing)}."));
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var integrity = Column(connection, "PRAGMA integrity_check;");
        if (integrity is not ["ok"])
        {
            problems.Add(new(LibraryPackageProblemKind.Damaged, string.Join("; ", integrity.Take(MaxReferenceDetails))));
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        CheckReferences(connection, problems);
        if (parsed is not null)
        {
            var count = Convert.ToInt64(Scalar(connection, $"SELECT COUNT(*) FROM {T.Items};"), CultureInfo.InvariantCulture);
            if (count != parsed.ItemCount)
            {
                problems.Add(new(LibraryPackageProblemKind.ItemCountMismatch, $"The manifest says {parsed.ItemCount} items; the package has {count}."));
            }
        }
    }

    private static void CheckReferences(SqliteConnection connection, List<LibraryPackageProblem> problems)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_key_check;";
        using var reader = command.ExecuteReader();
        var details = new List<string>();
        var count = 0;
        while (reader.Read())
        {
            count++;
            if (details.Count < MaxReferenceDetails)
            {
                details.Add($"{reader.GetString(0)} row {reader.GetValue(1)} -> {reader.GetString(2)}");
            }
        }

        if (count > 0)
        {
            var more = count > details.Count ? $" and {count - details.Count} more" : string.Empty;
            problems.Add(new(LibraryPackageProblemKind.BrokenReference, $"{count} broken references: {string.Join("; ", details)}{more}."));
        }
    }

    private static HashSet<string> Tables(SqliteConnection connection) =>
        [.. Column(connection, "SELECT name FROM sqlite_master WHERE type = 'table';")];

    private static Dictionary<string, string> ReadManifest(SqliteConnection connection)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT key, value FROM {T.Manifest};";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!reader.IsDBNull(0) && !reader.IsDBNull(1))
            {
                values[reader.GetString(0)] = reader.GetString(1);
            }
        }

        return values;
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Constant SQL of this assembly.
        command.CommandText = sql;
#pragma warning restore CA2100
        return command.ExecuteScalar();
    }

    private static List<string> Column(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Constant SQL of this assembly.
        command.CommandText = sql;
#pragma warning restore CA2100
        using var reader = command.ExecuteReader();
        var values = new List<string>();
        while (reader.Read())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    /// <summary>
    /// What the validation found so far, kept when SQLite throws part way.
    /// </summary>
    private sealed class ValidationState
    {
        public List<LibraryPackageProblem> Problems { get; } = [];

        public LibraryPackageManifest? Manifest { get; set; }

        public PackageFormatVersion? FormatVersion { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the file proved to be a package (its <c>application_id</c>).
        /// </summary>
        public bool HeaderRead { get; set; }

        public LibraryPackageValidation Result() => new(Manifest, Problems) { FormatVersion = FormatVersion };
    }
}
