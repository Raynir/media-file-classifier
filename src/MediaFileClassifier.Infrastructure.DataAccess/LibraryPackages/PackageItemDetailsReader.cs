using System.Globalization;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using Microsoft.Data.Sqlite;
using Keys = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.LibraryPackageFormat.ManifestKeys;
using T = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.LibraryPackageFormat.Tables;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

/// <summary>
/// Reads the tag count and description of some package items (E07-S09-T04). The package's run and tag tables have no
/// index by item, so each is read once for all the items, never once per item.
/// </summary>
internal static class PackageItemDetailsReader
{
    private const int ChunkSize = 500;

    internal static bool IsCurrentMajor(string path) =>
        ManifestValue(path, Keys.FormatVersion) is { } text
        && PackageFormatVersion.TryParse(text, out var version)
        && version.Major == LibraryPackageFormat.CurrentVersion.Major;

    internal static DateTimeOffset CreatedAt(string path) =>
        PackageEncoding.ReadTime(ManifestValue(path, Keys.CreatedAt) ?? string.Empty);

    internal static IReadOnlyDictionary<Guid, PackageItemDetails> Read(string path, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
    {
        using var connection = Open(path);
        var details = new Dictionary<Guid, PackageItemDetails>();
        foreach (var chunk in itemIds.Distinct().Chunk(ChunkSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadChunk(connection, chunk, details);
        }

        return details;
    }

    private static string? ManifestValue(string path, string key)
    {
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT value FROM {T.Manifest} WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as string;
    }

    private static void ReadChunk(SqliteConnection connection, Guid[] ids, Dictionary<Guid, PackageItemDetails> details)
    {
        var found = new List<Guid>(ids.Length);
        Query(connection, $"SELECT id FROM {T.Items} WHERE id IN ({{0}})", ids, reader => found.Add(Id(reader, 0)));

        // The current result of an analyzer is its last run; a rejected one contributes nothing.
        var last = new Dictionary<(Guid Item, string Analyzer), (Guid Run, DateTimeOffset At, bool Rejected)>();
        Query(
            connection,
            $"SELECT item_id, analyzer, id, completed_at, rejected_at FROM {T.AnalysisRuns} WHERE item_id IN ({{0}})",
            ids,
            reader =>
            {
                var key = (Id(reader, 0), reader.GetString(1));
                var run = (Run: Id(reader, 2), At: PackageEncoding.ReadTime(reader.GetString(3)), Rejected: !reader.IsDBNull(4));
                if (!last.TryGetValue(key, out var other) || run.At > other.At)
                {
                    last[key] = run;
                }
            });
        var current = last.Values.Where(run => !run.Rejected).Select(run => run.Run).ToHashSet();

        var tags = new Dictionary<Guid, HashSet<TagName>>();
        Query(
            connection,
            $"SELECT item_id, tag, source, run_id FROM {T.TagAssignments} WHERE item_id IN ({{0}})",
            ids,
            reader =>
            {
                if (reader.GetString(2) == nameof(MetadataSource.AI) && (reader.IsDBNull(3) || !current.Contains(Id(reader, 3))))
                {
                    return;
                }

                var item = Id(reader, 0);
                if (!tags.TryGetValue(item, out var names))
                {
                    tags[item] = names = [];
                }

                names.Add(TagName.From(reader.GetString(1)));
            });
        Query(
            connection,
            $"SELECT item_id, tag FROM {T.TagRejections} WHERE item_id IN ({{0}})",
            ids,
            reader => tags.GetValueOrDefault(Id(reader, 0))?.Remove(TagName.From(reader.GetString(1))));

        var descriptions = new Dictionary<Guid, (string Text, DateTimeOffset At)>();
        Query(
            connection,
            $"SELECT item_id, value, created_at, run_id FROM {T.AiFieldValues} WHERE item_id IN ({{0}}) AND field = '{nameof(DescriptiveField.Description)}' AND is_list = 0",
            ids,
            reader =>
            {
                var item = Id(reader, 0);
                var at = PackageEncoding.ReadTime(reader.GetString(2));
                if (current.Contains(Id(reader, 3)) && (!descriptions.TryGetValue(item, out var other) || at > other.At))
                {
                    descriptions[item] = (reader.GetString(1), at);
                }
            });
        Query(
            connection,
            $"SELECT item_id, value FROM {T.UserFieldValues} WHERE item_id IN ({{0}}) AND field = '{nameof(DescriptiveField.Description)}' AND is_list = 0",
            ids,
            reader => descriptions[Id(reader, 0)] = (reader.GetString(1), DateTimeOffset.MaxValue));

        foreach (var item in found)
        {
            details[item] = new PackageItemDetails(
                tags.GetValueOrDefault(item)?.Count ?? 0,
                descriptions.TryGetValue(item, out var description) ? description.Text : null);
        }
    }

    private static void Query(SqliteConnection connection, string sql, Guid[] ids, Action<SqliteDataReader> row)
    {
        using var command = connection.CreateCommand();
        var names = new string[ids.Length];
        for (var index = 0; index < ids.Length; index++)
        {
            names[index] = string.Create(CultureInfo.InvariantCulture, $"$p{index}");
            command.Parameters.AddWithValue(names[index], PackageEncoding.Guid(ids[index]));
        }

#pragma warning disable CA2100 // Constant SQL of this assembly, with parameter names only.
        command.CommandText = string.Format(CultureInfo.InvariantCulture, sql, string.Join(',', names));
#pragma warning restore CA2100
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            row(reader);
        }
    }

    private static Guid Id(SqliteDataReader reader, int ordinal) => PackageEncoding.ReadGuid(reader.GetFieldValue<byte[]>(ordinal));

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }
}
