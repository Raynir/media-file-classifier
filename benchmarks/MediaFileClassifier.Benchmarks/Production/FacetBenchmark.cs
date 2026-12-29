using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using MediaFileClassifier.Benchmarks.Data;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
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
/// Times the extended filters (MFC-207, budget 300 ms) and the facet counts (MFC-767, target 500 ms for all groups) on
/// the library that <see cref="ProductionBenchmark"/> prepared, with technical metadata, analysis runs, collections and
/// duplicates added.
/// </summary>
internal static class FacetBenchmark
{
    public const string Usage = """
        Usage: dotnet run -c Release --project benchmarks/MediaFileClassifier.Benchmarks -- facets [options]

          --library <dir>  The library the "production" benchmark prepared (default: %TEMP%\mfc-search-bench\Bench.mfc).
          --runs 10        Runs per scenario, after two warm-up runs.
          --only <text>    Only the scenarios whose name has this text.
          --statistics no  "yes" measures a library with query planner statistics. The app only makes them when the user
                           compacts the database, so most libraries have none.
        """;

    private static readonly FilterGroup[] AllGroups = Enum.GetValues<FilterGroup>();

    public static async Task<int> RunAsync(string[] args)
    {
        var directory = Path.Combine(Path.GetTempPath(), "mfc-search-bench", "Bench.mfc");
        var runs = 10;
        var only = string.Empty;
        var statistics = false;
        for (var i = 0; i < args.Length; i += 2)
        {
            var value = i + 1 < args.Length ? args[i + 1] : throw new ArgumentException($"{args[i]} needs a value.");
            switch (args[i])
            {
                case "--library":
                    directory = value;
                    break;
                case "--runs":
                    runs = int.Parse(value, CultureInfo.InvariantCulture);
                    break;
                case "--only":
                    only = value;
                    break;
                case "--statistics":
                    statistics = value == "yes";
                    break;
                default:
                    throw new ArgumentException($"Unknown option {args[i]}.{Environment.NewLine}{Usage}");
            }
        }

        if (!File.Exists(Path.Combine(directory, "populated")))
        {
            throw new ArgumentException($"{directory} isn't a prepared library; run the \"production\" benchmark first.");
        }

        if (!File.Exists(Path.Combine(directory, "facets")))
        {
            Console.WriteLine("Adding metadata, runs, collections and duplicates...");
            await PopulateAsync(Path.Combine(directory, "library.db"));
            await File.WriteAllTextAsync(Path.Combine(directory, "facets"), string.Empty);
        }

        await SetStatisticsAsync(Path.Combine(directory, "library.db"), statistics);
        var session = new Session();
        await using var services = new ServiceCollection()
            .AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance)
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .AddSingleton(TimeProvider.System)
            .AddSingleton<ILibrarySession>(session)
            .AddSingleton<IAnalysisProvenanceSource, Provenance>()
            .AddSingleton<ICapabilityService, CapabilityService>()
            .AddDataAccess()
            .AddMedia()
            .AddSingleton<FilterRegistry>()
            .AddSingleton<QueryMapper>()
            .BuildServiceProvider();
        await using var library = await services.GetRequiredService<ILibraryStore>().OpenAsync(directory);
        session.Current = library;
        using var index = new SearchIndex(session, NullLogger<SearchIndex>.Instance);
        await index.Ready;
        var filters = services.GetRequiredService<FilterRegistry>();
        var operators = services.GetRequiredService<QueryMapper>();
        using var encoder = new SemanticQueryEncoder(new AiProviderRegistry([], TimeProvider.System), session, TimeProvider.System);

        var model = (await library.Models.GetAllAsync()).Single(entry => entry.ModelName == "siglip2-bench");
        var vector = new float[model.EmbeddingDimension!.Value];
        new SyntheticEmbeddings(new Random(99), model.EmbeddingDimension.Value).NextQuery(vector);
        var browse = new CountFacetsQueryHandler(index, session, encoder, filters, operators, TimeProvider.System, NullLogger<CountFacetsQueryHandler>.Instance);
        var hybrid = new CountFacetsQueryHandler(new VectorIndex(index, SearchVector.FromVector(model.Id, vector)), session, encoder, filters, operators, TimeProvider.System, NullLogger<CountFacetsQueryHandler>.Instance);

        Console.WriteLine($"{await library.Items.CountAsync():N0} items, vectors {index.VectorState}, {Environment.ProcessorCount} CPUs, {runs} runs, planner statistics: {(statistics ? "yes" : "no")}");
        Console.WriteLine();
        Console.WriteLine("| Scenario | Result | Median ms | Max ms |");
        Console.WriteLine("|---|---|--:|--:|");

        var duration = ("duration", (FilterValue)new RangeValue(10, 60));
        var type = ("media-type", (FilterValue)new MultiSelectValue(["Video"]));
        var landscape = ("orientation", (FilterValue)new MultiSelectValue(["Landscape"]));
        var location = ("has-location", (FilterValue)new BooleanValue(true));
        var size = ("file-size", (FilterValue)new RangeValue(1024 * 1024, null));
        var favorite = ("favorite", (FilterValue)new BooleanValue(true));
        var tag = ("tags", (FilterValue)new IncludeExcludeValue(["beach"], null, matchAll: false));
        var text = ("contains-text", (FilterValue)new BooleanValue(true));
        foreach (var (name, state) in new (string, FilterState)[]
        {
            ("duration", State(duration)),
            ("duration + type", State(duration, type)),
            ("duration + orientation", State(duration, landscape)),
            ("size + location", State(size, location)),
            ("text + orientation", State(text, landscape)),
            ("duration + type + size", State(duration, type, size)),
            ("duration + orientation + tag", State(duration, landscape, tag)),
            ("text + location + favorite", State(text, location, favorite)),
        })
        {
            await MeasureAsync(
                "Filter: " + name,
                async () => (await index.SearchAsync(new SearchQuery { Filter = state.ApplyTo(SearchFilter.None, filters), Sort = SortMode.Date })).TotalCount.ToString("N0", CultureInfo.InvariantCulture));
        }

        // What the panel shows: 20 tag suggestions, here the most used tags, and every collection.
        var named = new Dictionary<string, IReadOnlyList<string>>
        {
            ["tags"] = await ReadTagsAsync(Path.Combine(directory, "library.db")),
            ["collection"] = [.. (await library.Collections.GetAllAsync()).Select(collection => collection.Id.ToString())],
        };
        foreach (var group in AllGroups)
        {
            await CountAsync($"Browse: {group}", browse, string.Empty, FilterState.Empty, [group]);
        }

        await CountAsync("Browse: all groups, nothing set", browse, string.Empty, FilterState.Empty, AllGroups);
        await CountAsync("Browse: all groups, type set", browse, string.Empty, State(type), AllGroups);
        await CountAsync("Browse: all groups, type + orientation + tag set", browse, string.Empty, State(type, landscape, tag), AllGroups);
        await CountAsync("Keyword search: all groups, nothing set", browse, "beach", FilterState.Empty, AllGroups);
        await CountAsync("Keyword search: all groups, type + orientation + tag set", browse, "beach", State(type, landscape, tag), AllGroups);
        await CountAsync("Hybrid search: all groups, nothing set", hybrid, "beach", FilterState.Empty, AllGroups);
        await CountAsync("Hybrid search: all groups, type set", hybrid, "beach", State(type), AllGroups);
        await CountAsync("Hybrid search: all groups, type + orientation + tag set", hybrid, "beach", State(type, landscape, tag), AllGroups);
        return 0;

        Task CountAsync(string name, CountFacetsQueryHandler handler, string words, FilterState state, FilterGroup[] groups) => MeasureAsync(
            name,
            async () =>
            {
                var counts = await handler.Handle(new CountFacetsQuery(new SearchMediaQuery { Text = words, Filters = state }, groups) { Values = named.Where(entry => groups.Contains(filters.Find(entry.Key)!.Group)).ToDictionary() }, CancellationToken.None);
                return $"{counts.Filters.Count} filters, {counts.Filters.Values.Sum(filter => filter.Counts.Count)} values";
            });

        async Task MeasureAsync(string name, Func<Task<string>> run)
        {
            if (!name.Contains(only, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            await run();
            var result = await run();
            var times = new List<double>();
            for (var i = 0; i < runs; i++)
            {
                var started = Stopwatch.GetTimestamp();
                await run();
                times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }

            times.Sort();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {name} | {result} | {(times[(times.Count - 1) / 2] + times[times.Count / 2]) / 2:F0} | {times[^1]:F0} |"));
        }
    }

    private static FilterState State(params (string Id, FilterValue Value)[] values) =>
        values.Aggregate(FilterState.Empty, (state, pair) => state.Set(pair.Id, pair.Value));

    // Values by the row number, so every run gives the same library: every item has a size, videos and animations a
    // duration, a third a place; two analysis runs each; 50 collections in two levels; 2,000 pairs of duplicates.
    private static async Task PopulateAsync(string database)
    {
        await using var connection = new SqliteConnection($"Data Source={database}");
        await connection.OpenAsync();
        await using var transaction = connection.BeginTransaction();
        var sql = new StringBuilder(
            """
            CREATE TEMP TABLE item AS SELECT row_number() OVER (ORDER BY "id") AS n, "id", "media_type", "status" FROM "media_item";
            INSERT INTO "technical_metadata" ("item_id", "orientation", "extracted_at")
                SELECT "id", 1, 0 FROM item WHERE "id" NOT IN (SELECT "item_id" FROM "technical_metadata");
            UPDATE "technical_metadata" SET
                "width" = CASE i.n % 5 WHEN 0 THEN 3000 WHEN 1 THEN 2000 ELSE 4000 END,
                "height" = CASE i.n % 5 WHEN 0 THEN 4000 WHEN 1 THEN 2000 ELSE 3000 END,
                "orientation" = CASE i.n % 7 WHEN 0 THEN 6 ELSE 1 END,
                "duration" = CASE WHEN i."media_type" = 0 THEN NULL ELSE (i.n * 7919 % 600) * 1000 END,
                "location_latitude" = CASE i.n % 3 WHEN 0 THEN 52.5 END,
                "location_longitude" = CASE i.n % 3 WHEN 0 THEN 13.4 END
            FROM item i WHERE i."id" = "technical_metadata"."item_id";
            UPDATE "media_item" SET "is_favorite" = i.n % 20 = 0, "review_status" = i.n % 4 = 0, "review_outcome" = CASE i.n % 4 WHEN 0 THEN i.n % 3 END
            FROM item i WHERE i."id" = "media_item"."id";
            INSERT INTO "duplicate_group" ("id", "type", "state", "created_at", "state_changed_at")
                SELECT printf('00000000-0000-4000-8000-%012d', n), 0, 0, 0, 0 FROM item WHERE n <= 2000;
            INSERT INTO "duplicate_group_member" ("group_id", "item_id", "joined_at")
                SELECT printf('00000000-0000-4000-8000-%012d', (n + 1) / 2), "id", 0 FROM item WHERE n <= 4000;
            INSERT INTO "collection" ("id", "name", "parent_id", "created_at")
                SELECT printf('00000000-0000-4000-9000-%012d', n), 'Collection ' || n, NULL, 0 FROM item WHERE n <= 10;
            INSERT INTO "collection" ("id", "name", "parent_id", "created_at")
                SELECT printf('00000000-0000-4000-9000-%012d', n), 'Collection ' || n, printf('00000000-0000-4000-9000-%012d', n % 10 + 1), 0 FROM item WHERE n BETWEEN 11 AND 50;
            INSERT INTO "collection_membership" ("collection_id", "item_id", "added_at")
                SELECT printf('00000000-0000-4000-9000-%012d', n % 50 + 1), "id", 0 FROM item WHERE n % 2 = 0;
            """);
        foreach (var (analyzer, prefix) in new[] { (AnalyzerKeys.Describer, 'a'), (AnalyzerKeys.Ocr, 'b') })
        {
            sql.AppendLine(CultureInfo.InvariantCulture, $"""
                INSERT INTO "analysis_run" ("id", "item_id", "analyzer", "provider_id", "model_id", "model_version", "prompt_version", "started_at", "completed_at", "status", "is_active", "is_staged")
                    SELECT printf('{prefix}0000000-0000-4000-8000-%012d', n), "id", '{analyzer}', 'bench', (SELECT "id" FROM "model_registration" LIMIT 1), '1', CASE n % 10 WHEN 0 THEN 'old' ELSE 'new' END, 0, 0, {(int)AnalysisRunStatus.Completed}, 1, 0
                    FROM item WHERE "status" = 2;
                """);
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql.ToString();
        command.CommandTimeout = 600;
        await command.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
        command.Transaction = null;
        command.CommandText = "DROP TABLE item; PRAGMA wal_checkpoint(TRUNCATE);";
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<List<string>> ReadTagsAsync(string database)
    {
        await using var connection = new SqliteConnection($"Data Source={database};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """SELECT "tag_key" FROM "tag_assignment" GROUP BY "tag_key" ORDER BY count(*) DESC, "tag_key" LIMIT 20""";
        await using var reader = await command.ExecuteReaderAsync();
        var tags = new List<string>();
        while (await reader.ReadAsync())
        {
            tags.Add(reader.GetString(0));
        }

        return tags;
    }

    private static async Task SetStatisticsAsync(string database, bool wanted)
    {
        await using var connection = new SqliteConnection($"Data Source={database};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 600;
        command.CommandText = """SELECT count(*) FROM "sqlite_master" WHERE "name" = 'sqlite_stat1'""";
        var exist = Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture) > 0;
        if (exist != wanted)
        {
            command.CommandText = wanted ? "ANALYZE;" : """DROP TABLE IF EXISTS "sqlite_stat4"; DROP TABLE "sqlite_stat1";""";
            await command.ExecuteNonQueryAsync();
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

    private sealed class Provenance : IAnalysisProvenanceSource
    {
        public IReadOnlyList<AnalyzerProvenance> GetCurrent() =>
        [
            new(AnalyzerKeys.Describer, "bench", "siglip2-bench", "1", "new"),
            new(AnalyzerKeys.Ocr, "bench", "siglip2-bench", "1", "new"),
            new(AnalyzerKeys.Embedding, "bench", "siglip2-bench", "1", null),
        ];
    }

    // Adds the vector the text encoder would give, so the search is a hybrid one without the model installed.
    private sealed class VectorIndex(ISearchIndex index, SearchVector vector) : ISearchIndex
    {
        public event EventHandler? VectorStateChanged
        {
            add => index.VectorStateChanged += value;
            remove => index.VectorStateChanged -= value;
        }

        public VectorIndexState VectorState => index.VectorState;

        public Task<SearchResults> SearchAsync(SearchQuery query, CancellationToken cancellationToken = default) => index.SearchAsync(query with { Vector = vector }, cancellationToken);

        public Task RebuildAsync(IProgress<double>? progress = null, CancellationToken cancellationToken = default) => index.RebuildAsync(progress, cancellationToken);

        public async IAsyncEnumerable<FacetCounts> CountFacetsAsync(SearchQuery query, IReadOnlyList<FacetRequest> facets, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var counts in index.CountFacetsAsync(query with { Vector = vector }, facets, cancellationToken))
            {
                yield return counts;
            }
        }
    }
}
