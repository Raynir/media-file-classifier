using System.Diagnostics;
using System.Globalization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.AI;
using MediaFileClassifier.Infrastructure.Capabilities;
using MediaFileClassifier.Infrastructure.DataAccess;
using MediaFileClassifier.Infrastructure.Media;
using MediaFileClassifier.Infrastructure.Search;
using MediaFileClassifier.UseCases.Embeddings;
using MediaFileClassifier.UseCases.Search.CountFacets;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.Query;
using MediaFileClassifier.UseCases.Search.SearchMedia;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Benchmarks.Production;

/// <summary>
/// Times the filters of custom fields and their counts (MFC-521) on a copy of a real library whose items all have a value
/// of each type, against the D031 budget of 200 ms. An item list has no vectors, so a search is a keyword search.
/// </summary>
internal static class FieldFilterBenchmark
{
    public const string Usage = """
        Usage: dotnet run -c Release --project benchmarks/MediaFileClassifier.Benchmarks -- fields [options]

          --source <dir>  Library to copy, read-only (default: C:\gb2\data\libs\Bench.mfc).
          --work <dir>    Where the copy is kept and reused (default: %TEMP%\mfc-field-bench).
          --runs 10       Runs per scenario, after two warm-up runs.
          --counts yes    "no" leaves out the counts of the panel, which take most of the time.
        """;

    private static readonly (string Name, CustomFieldType Type, int EveryNth)[] Fields =
    [
        ("Text", CustomFieldType.Text, 1),
        ("Number", CustomFieldType.Number, 1),
        ("Date", CustomFieldType.Date, 1),
        ("Choice", CustomFieldType.Choice, 1),
        ("Rating", CustomFieldType.Rating, 1),
        ("Sparse", CustomFieldType.Number, 100),
    ];

    public static async Task<int> RunAsync(string[] args)
    {
        var source = @"C:\gb2\data\libs\Bench.mfc";
        var work = Path.Combine(Path.GetTempPath(), "mfc-field-bench");
        var runs = 10;
        var counts = true;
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
                case "--counts":
                    counts = value != "no";
                    break;
                default:
                    throw new ArgumentException($"Unknown option {args[i]}.{Environment.NewLine}{Usage}");
            }
        }

        var directory = Path.Combine(work, "Fields.mfc");
        var session = new Session();
        await using var services = new ServiceCollection()
            .AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance)
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddSingleton(TimeProvider.System)
            .AddSingleton<ILibrarySession>(session)
            .AddSingleton<ICapabilityService, CapabilityService>()
            .AddDataAccess()
            .AddMedia()
            .BuildServiceProvider();
        var store = services.GetRequiredService<ILibraryStore>();
        if (!File.Exists(Path.Combine(directory, "populated")))
        {
            await PrepareAsync(store, source, directory);
        }

        await using var library = await store.OpenAsync(directory);
        session.Current = library;
        using var index = new SearchIndex(session, NullLogger<SearchIndex>.Instance);
        await index.Ready;
        var registry = new FilterRegistry([]);
        await new CustomFieldFilters(session, registry, services.GetRequiredService<ICustomFieldFilterFactory>(), NullLogger<CustomFieldFilters>.Instance).EnsureLoadedAsync();
        using var encoder = new SemanticQueryEncoder(new AiProviderRegistry([], TimeProvider.System), session, TimeProvider.System);
        var counting = new CountFacetsQueryHandler(index, session, encoder, registry, ActivatorUtilities.CreateInstance<QueryMapper>(services, registry), TimeProvider.System, NullLogger<CountFacetsQueryHandler>.Instance);
        var choices = registry.CustomFields.Single(filter => filter.Field.Field.Name == "Choice").Field.Choices.Select(choice => choice.Id.ToString()).ToList();

        var scenarios = new (string Name, FilterState State)[]
        {
            ("no filter", FilterState.Empty),
            ("text contains", State(("Text", new TextValue("paris winter")))),
            ("text no value", State(("Text", new TextValue(null) { OrNone = true }))),
            ("number, half", State(("Number", new RangeValue(null, 50_000)))),
            ("number, few", State(("Number", new RangeValue(100, 200)))),
            ("number, few or none", State(("Sparse", new RangeValue(100, 200) { OrNone = true }))),
            ("date, half", State(("Date", new DateRangeValue(null, null, new DateTimeOffset(2012, 1, 1, 0, 0, 0, TimeSpan.Zero))))),
            ("choice, one", State(("Choice", new MultiSelectValue([choices[0]])))),
            ("choice, ten or none", State(("Choice", new MultiSelectValue([ICustomFieldFilter.NoValue, .. choices.Take(10)])))),
            ("rating, 3 and up", State(("Rating", new MultiSelectValue(["3"])))),
            ("rating, 1 and up", State(("Rating", new MultiSelectValue(["1"])))),
            ("rating + number + choice", State(("Rating", new MultiSelectValue(["3"])), ("Number", new RangeValue(null, 50_000)), ("Choice", new MultiSelectValue([.. choices.Take(10)])))),
            ("all five types", State(("Rating", new MultiSelectValue(["2"])), ("Number", new RangeValue(null, 80_000)), ("Choice", new MultiSelectValue([.. choices.Take(15)])), ("Date", new DateRangeValue(null, new DateTimeOffset(2002, 1, 1, 0, 0, 0, TimeSpan.Zero), null)), ("Text", new TextValue("anna")))),
        };
        Console.WriteLine($"{await library.Items.CountAsync():N0} items, {Environment.ProcessorCount} CPUs, {runs} runs, median / max ms");
        Console.WriteLine("| Filter | Items | Browse, by date | Keyword search | Counts, browse | Counts, keyword |");
        Console.WriteLine("|---|--:|--:|--:|--:|--:|");
        foreach (var (name, state) in scenarios)
        {
            var filter = state.ApplyTo(SearchFilter.None, registry);
            var items = (await index.SearchAsync(new SearchQuery { Filter = filter, Sort = SortMode.Date })).TotalCount;
            string[] cells =
            [
                await TimeAsync(runs, () => index.SearchAsync(new SearchQuery { Filter = filter, Sort = SortMode.Date })),
                await TimeAsync(runs, () => index.SearchAsync(new SearchQuery { Text = "img", Filter = filter })),
                counts ? await TimeAsync(runs, () => CountAsync(string.Empty, state)) : "-",
                counts ? await TimeAsync(runs, () => CountAsync("img", state)) : "-",
            ];
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {name} | {items:N0} | {string.Join(" | ", cells)} |"));
        }

        return 0;

        FilterState State(params (string Field, FilterValue Value)[] values) => values.Aggregate(
            FilterState.Empty,
            (state, pair) => state.Set(registry.CustomFields.Single(filter => filter.Field.Field.Name == pair.Field).Id, pair.Value));

        Task CountAsync(string text, FilterState state) =>
            counting.Handle(new CountFacetsQuery(new SearchMediaQuery { Text = text, Filters = state }, [FilterGroup.Custom]), CancellationToken.None);
    }

    private static async Task<string> TimeAsync(int runs, Func<Task> run)
    {
        await run();
        await run();
        var times = new List<double>();
        for (var i = 0; i < runs; i++)
        {
            var started = Stopwatch.GetTimestamp();
            await run();
            times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        times.Sort();
        return string.Create(CultureInfo.InvariantCulture, $"{(times[(times.Count - 1) / 2] + times[times.Count / 2]) / 2:F0} / {times[^1]:F0}");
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
        string[] words = ["anna", "paris winter", "family", "lake", "grandmother", "album", "letter", "archive", "summer", "house"];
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
                CustomFieldType.Number => "d.doc_id * 7919 % 1000000 / 10.0",
                CustomFieldType.Date => "730000 + d.doc_id * 7919 % 9000",
                CustomFieldType.Rating => "1 + d.doc_id * 7919 % 5",
                _ => "NULL",
            };
            var choices = type == CustomFieldType.Choice
                ? $"(SELECT id FROM custom_field_choice WHERE field_id = '{field}' AND position = d.doc_id * 7919 % 20)"
                : "NULL";
            var text = type == CustomFieldType.Text
                ? string.Join(" || ' ' || ", Enumerable.Range(1, 5).Select(n => $"CASE d.doc_id * {n * 31} / {n * 7} % 10 {string.Concat(words.Select((word, at) => $"WHEN {at} THEN '{word}' "))}END"))
                : "NULL";
            sql.Add($"INSERT INTO custom_value (item_id, field_id, type, text, number, choice_id, updated_at) SELECT d.item_id, '{field}', {(int)type}, {text}, {number}, {choices}, 0 FROM search_document d WHERE d.doc_id % {nth} = 0");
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

    private sealed class Session : ILibrarySession
    {
        public event EventHandler? CurrentChanged;

        public IOpenLibrary? Current { get; set; }

        public Task SetCurrentAsync(IOpenLibrary? library)
        {
            Current = library;
            CurrentChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }
}
