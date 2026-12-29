using System.Diagnostics;
using System.Globalization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.DataAccess;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Benchmarks.Production;

/// <summary>
/// Times lists sorted by custom fields (MFC-1228) against the built-in orders, on a copy of a real library with a value
/// of each type on every item, and one field that few items have. No embeddings: sorting doesn't read them.
/// </summary>
internal static class SortBenchmark
{
    public const string Usage = """
        Usage: dotnet run -c Release --project benchmarks/MediaFileClassifier.Benchmarks -- sorts [options]

          --source <dir>  Library to copy, read-only (default: C:\gb2\data\libs\Bench.mfc).
          --work <dir>    Where the copy is kept and reused (default: %TEMP%\mfc-sort-bench).
          --runs 10       Runs per scenario, after one warm-up run.
        """;

    private static readonly (string Name, CustomFieldType Type, int EveryNth)[] Fields =
    [
        ("Number", CustomFieldType.Number, 1),
        ("Date", CustomFieldType.Date, 1),
        ("Choice", CustomFieldType.Choice, 1),
        ("Rating", CustomFieldType.Rating, 1),
        ("Number, 1% filled", CustomFieldType.Number, 100),
    ];

    public static async Task<int> RunAsync(string[] args)
    {
        var source = @"C:\gb2\data\libs\Bench.mfc";
        var work = Path.Combine(Path.GetTempPath(), "mfc-sort-bench");
        var runs = 10;
        for (var i = 0; i < args.Length; i += 2)
        {
            var value = i + 1 < args.Length ? args[i + 1] : throw new ArgumentException($"{args[i]} needs a value.");
            switch (args[i])
            {
                case "--source":
                    source = value;
                    break;
                case "--work":
                    work = value;
                    break;
                case "--runs":
                    runs = int.Parse(value, CultureInfo.InvariantCulture);
                    break;
                default:
                    throw new ArgumentException($"Unknown option {args[i]}.{Environment.NewLine}{Usage}");
            }
        }

        var directory = Path.Combine(work, "Sorts.mfc");
        await using var services = new ServiceCollection()
            .AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance)
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddDataAccess()
            .BuildServiceProvider();
        var store = services.GetRequiredService<ILibraryStore>();
        if (!File.Exists(Path.Combine(directory, "populated")))
        {
            await PrepareAsync(store, source, directory);
        }

        await using var library = await store.OpenAsync(directory);
        var definitions = await library.CustomFields.GetAllAsync();
        var sorts = new (string Name, SortMode Mode, Id<CustomField>? Field)[] { ("Name (built in)", SortMode.Name, null), ("Date (built in)", SortMode.Date, null), ("Size (built in)", SortMode.Size, null) }
            .Concat(definitions.Select(definition => (Name: definition.Field.Name, Mode: SortMode.CustomField, Field: (Id<CustomField>?)definition.Field.Id)))
            .ToList();
        var images = new SearchFilter { MediaTypes = [MediaType.Image] };
        Console.WriteLine($"{Environment.ProcessorCount} logical CPUs, {runs} runs, 200-item pages, p50 / p95 ms, the worse direction.");
        Console.WriteLine($"{"Order",-20}{"first page",16}{"offset 40k",16}{"offset 90k",16}{"images, first",16}{"images, 40k",16}{"word, first",16}");
        foreach (var sort in sorts)
        {
            Func<bool, int, SearchFilter, Task> list = (reverse, offset, filter) => library.Search.ListAsync(filter, sort.Mode, reverse, offset, 200, null, sort.Field);
            string[] cells =
            [
                await TimeAsync(runs, reverse => list(reverse, 0, SearchFilter.None)),
                await TimeAsync(runs, reverse => list(reverse, 40_000, SearchFilter.None)),
                await TimeAsync(runs, reverse => list(reverse, 90_000, SearchFilter.None)),
                await TimeAsync(runs, reverse => list(reverse, 0, images)),
                await TimeAsync(runs, reverse => list(reverse, 40_000, images)),
                await TimeAsync(runs, reverse => library.Search.FindKeywordMatchesAsync(
                    new KeywordSearch(["img"], SearchFilter.None, new KeywordFieldWeights(), sort.Mode, reverse, 0, 200) { SortFieldId = sort.Field })),
            ];
            Console.WriteLine($"{sort.Name,-20}{string.Concat(cells.Select(cell => $"{cell,16}"))}");
        }

        return 0;
    }

    private static async Task<string> TimeAsync(int runs, Func<bool, Task> run)
    {
        var worst = (P50: 0.0, P95: 0.0);
        foreach (var reverse in new[] { false, true })
        {
            await run(reverse);
            var times = new List<double>();
            for (var i = 0; i < runs; i++)
            {
                var watch = Stopwatch.StartNew();
                await run(reverse);
                times.Add(watch.Elapsed.TotalMilliseconds);
            }

            times.Sort();
            var result = (P50: times[times.Count / 2], P95: times[(int)((times.Count - 1) * 0.95)]);
            worst = result.P50 > worst.P50 ? result : worst;
        }

        return $"{worst.P50:F0} / {worst.P95:F0}";
    }

    private static async Task PrepareAsync(ILibraryStore store, string source, string directory)
    {
        Console.WriteLine($"Copying {source} to {directory}...");
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        Directory.CreateDirectory(Path.Combine(directory, "thumbnails"));
        var database = Path.Combine(directory, "library.db");

        // VACUUM INTO reads one consistent snapshot, without touching the source (D073).
        await ExecuteAsync($"Data Source={Path.Combine(source, "library.db")};Mode=ReadOnly;Pooling=False", $"VACUUM INTO '{database.Replace("'", "''", StringComparison.Ordinal)}'");
        await using (await store.OpenAsync(directory))
        {
        }

        SqliteConnection.ClearAllPools();
        var sql = new List<string>();
        for (var i = 0; i < Fields.Length; i++)
        {
            var (name, type, nth) = Fields[i];
            var field = Id<CustomField>.New();
            sql.Add($"INSERT INTO custom_field (id, name, name_key, type, position, created_at) VALUES ('{field}', '{name}', '{name.ToUpperInvariant()}', {(int)type}, {i}, 0)");
            if (type == CustomFieldType.Choice)
            {
                sql.AddRange(Enumerable.Range(0, 20).Select(choice => $"INSERT INTO custom_field_choice (id, field_id, name, name_key, position) VALUES ('{Id<CustomFieldChoice>.New()}', '{field}', 'Choice {choice}', 'CHOICE {choice}', {choice})"));
            }

            var number = type switch
            {
                CustomFieldType.Number => "abs(random()) % 1000000 / 10.0",
                CustomFieldType.Date => "730000 + abs(random()) % 9000",
                CustomFieldType.Rating => "1 + abs(random()) % 5",
                _ => "NULL",
            };
            var choices = type == CustomFieldType.Choice
                ? $"(SELECT id FROM custom_field_choice WHERE field_id = '{field}' AND position = d.doc_id * 7919 % 20)"
                : "NULL";
            sql.Add($"INSERT INTO custom_value (item_id, field_id, type, number, choice_id, updated_at) SELECT d.item_id, '{field}', {(int)type}, {number}, {choices}, 0 FROM search_document d WHERE d.doc_id % {nth} = 0");
        }

        await ExecuteAsync($"Data Source={database};Pooling=False", [.. sql]);
        await File.WriteAllTextAsync(Path.Combine(directory, "populated"), string.Empty);
    }

    private static async Task ExecuteAsync(string connectionString, params string[] statements)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using var transaction = statements.Length > 1 ? connection.BeginTransaction() : null;
        foreach (var statement in statements)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
#pragma warning disable CA2100 // built from constants and the benchmark's own options
            command.CommandText = statement;
#pragma warning restore CA2100
            await command.ExecuteNonQueryAsync();
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync();
        }
    }
}
