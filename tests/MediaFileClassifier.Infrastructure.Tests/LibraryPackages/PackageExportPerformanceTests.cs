using System.Diagnostics;
using System.Globalization;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.TestSupport;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Timing;
using Microsoft.Data.Sqlite;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

/// <summary>
/// How long the metadata export takes as the library grows (MFC-1190). A plain run uses a small library and checks the
/// package; with <c>MFC_PERF_TESTS=1</c> the library has 10,000 items and the time is asserted.
/// <c>MFC_EXPORT_BENCHMARK_ITEMS</c> sets another number of items, e.g. 100000, and the times are written to the test
/// output and appended to the file <c>MFC_EXPORT_BENCHMARK_RESULTS</c> names, if set.
/// </summary>
/// <remarks>
/// Of every 30 items half have an AI run with a title, a description and three tags, a third have user values and
/// tags, a fifth are favorites and a tenth are in a collection.
/// </remarks>
[Collection(TimingTestsCollection.Name)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Test SQL from constants.")]
public sealed class PackageExportPerformanceTests : IAsyncLifetime
{
    private const int FullCount = 10_000;
    private const int SmallCount = 200;
    private const int SeedBatch = 2_000;
    private const string ItemsVariable = "MFC_EXPORT_BENCHMARK_ITEMS";
    private const string ResultsVariable = "MFC_EXPORT_BENCHMARK_RESULTS";

    private static readonly DateTimeOffset Now = LibraryTestBed.Start;

    private readonly TemporaryFolder output = new();
    private LibraryTestBed source = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        source = await LibraryTestBed.CreateAsync();
        source.ChecksHistory = false; // The rows are written straight into the tables.
    }

    public async ValueTask DisposeAsync()
    {
        await source.DisposeAsync();
        output.Dispose();
    }

    [Fact]
    public async Task Export_OfALargeLibrary_WritesEveryItem_AndIsFast()
    {
        var count = Environment.GetEnvironmentVariable(ItemsVariable) is { Length: > 0 } items
            ? int.Parse(items, CultureInfo.InvariantCulture)
            : TestPerformance.Enabled ? FullCount : SmallCount;
        await SeedAsync(count);
        var path = output.Combine("large" + LibraryPackageFormat.Extension);

        var clock = Stopwatch.StartNew();
        var result = await source.Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, path, cancellationToken: Token);
        var elapsed = clock.Elapsed;
        await ReportAsync($"{count} items, export: {Seconds(elapsed)}, {new FileInfo(path).Length / (1024 * 1024)} MB, peak memory {PeakMemory()}.");

        Assert.Equal(count, result.ItemCount);
        await using (var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False"))
        {
            await connection.OpenAsync(Token);
            Assert.Equal(count, await ScalarAsync(connection, "SELECT COUNT(*) FROM items"));
            Assert.Equal(0, await ScalarAsync(connection, "SELECT COUNT(*) FROM pragma_foreign_key_check"));
        }

        if (TestPerformance.Enabled)
        {
            // A linear writer takes about 1 s for 10,000 items on a developer machine; the old one took 13.5 s.
            var share = Math.Max(1, count / (double)FullCount);
            Assert.True(elapsed < TimeSpan.FromSeconds(8) * share, $"The export took {Seconds(elapsed)}.");
        }
    }

    private static async Task<long> ScalarAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)(await command.ExecuteScalarAsync(Token))!;
    }

    private static string Seconds(TimeSpan time) => string.Create(CultureInfo.InvariantCulture, $"{time.TotalSeconds:F1} s");

    private static string PeakMemory()
    {
        using var process = Process.GetCurrentProcess();
        return string.Create(CultureInfo.InvariantCulture, $"{process.PeakWorkingSet64 / (1024 * 1024)} MB");
    }

    private static async Task ReportAsync(string line)
    {
        TestContext.Current.SendDiagnosticMessage(line);
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        if (Environment.GetEnvironmentVariable(ResultsVariable) is { Length: > 0 } results)
        {
            await File.AppendAllTextAsync(results, line + Environment.NewLine, Token);
        }
    }

    // Written directly: the repositories would index the text of every item, which is not what is measured.
    private async Task SaveAsync(IEnumerable<object> rows)
    {
        await using var db = await new LibraryConnectionFactory(source.Temporary.DatabasePath).CreateContextAsync(tracking: true, Token);
        db.AddRange(rows);
        await db.SaveChangesAsync(Token);
    }

    private async Task SeedAsync(int count)
    {
        var model = ModelRegistration.Create("local", "qwen-vl", "3", null, null, Now);
        await source.Library.Models.AddAsync(model, Token);
        var collection = Collection.Create("Trips", Now);
        await SaveAsync([collection]);
        foreach (var numbers in Enumerable.Range(0, count).Chunk(SeedBatch))
        {
            var items = new List<MediaItem>();
            var rows = new List<object>();
            foreach (var number in numbers)
            {
                var item = source.NewItem(number);
                items.Add(item);
                var kind = number % 30;
                if (kind % 5 == 0)
                {
                    item.SetFavorite(true, Now.AddDays(1));
                }

                if (kind % 2 == 0)
                {
                    var run = new AnalysisRun(
                        Id<AnalysisRun>.New(), item.Id, AnalyzerKeys.Describer, "local", model.Id, model.Version, "p1",
                        Now, Now.AddMinutes(1), AnalysisRunStatus.Completed, null, isActive: true, rejectedAt: null);
                    rows.AddRange(
                        run,
                        AiFieldValue.For(run, DescriptiveField.Title, FieldValue.FromText($"Lighthouse {number}"), 0.9, Now),
                        AiFieldValue.For(run, DescriptiveField.Description, FieldValue.FromText($"A white lighthouse on a rocky shore at sunset, picture {number}"), 0.8, Now),
                        TagAssignment.Ai(run, TagName.From("lighthouse"), 0.9, Now),
                        TagAssignment.Ai(run, TagName.From("sea"), 0.8, Now),
                        TagAssignment.Ai(run, TagName.From($"place {number % 500}"), 0.7, Now));
                }

                if (kind % 3 == 0)
                {
                    rows.AddRange(
                        UserFieldValue.Edited(item.Id, DescriptiveField.Title, FieldValue.FromText($"My picture {number}"), Now),
                        TagAssignment.UserEdited(item.Id, TagName.From("family"), Now),
                        TagAssignment.UserEdited(item.Id, TagName.From($"trip {number % 200}"), Now));
                }

                if (kind % 10 == 0)
                {
                    rows.Add(new CollectionMembership(collection.Id, item.Id, Now, number));
                }
            }

            await source.Library.Items.AddRangeAsync(items, Token);
            await SaveAsync(rows);
        }
    }
}
