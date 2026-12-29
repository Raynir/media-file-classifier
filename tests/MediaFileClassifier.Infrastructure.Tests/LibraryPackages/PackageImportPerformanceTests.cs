using System.Diagnostics;
using System.Globalization;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;
using MediaFileClassifier.Infrastructure.Matching;
using MediaFileClassifier.Infrastructure.Paths;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.TestSupport;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using T = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.LibraryPackageFormat.Tables;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

/// <summary>
/// How long a metadata import takes to match and to merge a package as large as the library (E07-S09). A plain run uses a
/// small library and checks the result; with <c>MFC_PERF_TESTS=1</c> both sides have 10,000 items and the times are
/// asserted. <c>MFC_IMPORT_BENCHMARK_ITEMS</c> sets another number of items, e.g. 100000 (6 to 9 minutes; the bounds grow with it above 10,000), and the times are
/// written to the test output and appended to the file <c>MFC_IMPORT_BENCHMARK_RESULTS</c> names, if set.
/// </summary>
/// <remarks>
/// Of every 20 package items 12 match by content hash, 5 by fingerprint, 1 is a look-alike, 1 has only its name and size
/// in common, and 1 is unmatched. All have a perceptual hash. Half have an AI run, a third user values and tags, a fifth
/// are favorites and a tenth are in a collection. A tenth of the library's items are reviewed, and as many have a
/// different user title.
/// </remarks>
[Collection(TimingTestsCollection.Name)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Test SQL from constants.")]
public sealed class PackageImportPerformanceTests : IAsyncLifetime
{
    private const int FullCount = 10_000;
    private const int SmallCount = 200;
    private const int SeedBatch = 2_000;

    // The writer's time grows with the square of the items (25,000 took 116 s), so a large package is written in parts.
    private const int PackagePart = 5_000;

    // Another number of items than the two above, to see how the times scale.
    private const string ItemsVariable = "MFC_IMPORT_BENCHMARK_ITEMS";

    // When set, the times are appended to this file too.
    private const string ResultsVariable = "MFC_IMPORT_BENCHMARK_RESULTS";

    private static readonly DateTimeOffset Now = LibraryTestBed.Start;

    private readonly TemporaryFolder output = new();
    private readonly TemporaryFolder appData = new();
    private LibraryTestBed source = null!;
    private LibraryTestBed target = null!;

    /// <summary>
    /// How a package item is found in the library.
    /// </summary>
    private enum Tier
    {
        Content,
        Fingerprint,
        LookAlike,
        Name,
        Unmatched,
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        source = await LibraryTestBed.CreateAsync();
        target = await LibraryTestBed.CreateAsync();

        // The rows are written straight into the tables.
        source.ChecksHistory = false;
        target.ChecksHistory = false;
    }

    public async ValueTask DisposeAsync()
    {
        await source.DisposeAsync();
        await target.DisposeAsync();
        output.Dispose();
        appData.Dispose();
    }

    [Fact]
    public async Task Import_OfAPackageAsLargeAsTheLibrary_MatchesAndMergesEveryItem_AndIsFast()
    {
        var count = Environment.GetEnvironmentVariable(ItemsVariable) is { Length: > 0 } items
            ? int.Parse(items, CultureInfo.InvariantCulture)
            : TestPerformance.Enabled ? FullCount : SmallCount;
        var clock = Stopwatch.StartNew();
        await SeedSourceAsync(count);
        await SeedTargetAsync(count);
        var seeded = clock.Elapsed;
        var path = output.Combine("large" + LibraryPackageFormat.Extension);
        await WritePackageAsync(path);
        var written = clock.Elapsed;
        var reader = new LibraryPackageReader(new LibraryPackageValidator(), new AppPaths(appData.Path), NullLogger<LibraryPackageReader>.Instance, []);
        var opened = await reader.OpenAsync(path, Token);
        await using var package = opened.Package ?? throw new InvalidOperationException(opened.Refusal!.Detail);
        await ReportAsync($"{count} items, setup: seeding {Seconds(seeded)}, writing the package {Seconds(written - seeded)}, opening it {Seconds(clock.Elapsed - written)}, peak memory {PeakMemory()}.");

        clock.Restart();
        var matches = await new PackageItemMatcher(new FileMatcherFactory()).MatchAsync(target.Library, package, cancellationToken: Token);
        var matching = clock.Elapsed;
        await ReportAsync($"{count} items, matching: {Seconds(matching)}, peak memory {PeakMemory()}.");

        var pairs = matches.Items
            .Where(match => match.Outcome == PackageMatchOutcome.Matched)
            .SelectMany(match => match.Candidates.Select(candidate => new PackageMergePair(match.Item.Id, candidate.ItemId)))
            .ToList();
        clock.Restart();
        var progress = new MergeTimes(clock);
        var merge = await target.Library.PackageMerger.MergeAsync(package.ReadPath, pairs, progress: progress, cancellationToken: Token);
        var merging = clock.Elapsed;
        await ReportAsync($"{count} items, merge of {pairs.Count} pairs: {Seconds(merging)} ({progress.Describe(pairs.Count, merging)}), {merge.Conflicts.Count} conflicts, {merge.ReturnedToReview.Count} returned to review, peak memory {PeakMemory()}.");

        var tiers = Enumerable.Range(0, count).CountBy(TierOf).ToDictionary();
        Assert.Equal(tiers[Tier.Content], matches.CountsByKind[PackageMatchKind.ContentHash]);
        Assert.Equal(tiers[Tier.Fingerprint], matches.CountsByKind[PackageMatchKind.Fingerprint]);
        Assert.Equal(tiers[Tier.LookAlike] + tiers[Tier.Name], matches.NeedsReviewCount);
        Assert.Equal(tiers[Tier.Unmatched], matches.UnmatchedCount);
        Assert.Equal(tiers[Tier.Content] + tiers[Tier.Fingerprint], merge.MergedCount);
        Assert.NotEmpty(merge.Conflicts);
        Assert.NotEmpty(merge.ReturnedToReview);
        Assert.Equal(1, merge.LibraryData.CollectionsAdded);
        if (TestPerformance.Enabled)
        {
            // About three times the slower of two runs on a developer machine: for 100,000 items 29 and 57 s to
            // match, 158 and 244 s to merge.
            var share = Math.Max(1, count / (double)FullCount);
            Assert.True(matching < TimeSpan.FromSeconds(20) * share, $"Matching took {Seconds(matching)}.");
            Assert.True(merging < TimeSpan.FromSeconds(75) * share, $"The merge took {Seconds(merging)}.");
        }
    }

    private static Tier TierOf(int number) => (number % 20) switch
    {
        < 12 => Tier.Content,
        < 17 => Tier.Fingerprint,
        17 => Tier.LookAlike,
        18 => Tier.Name,
        _ => Tier.Unmatched,
    };

    // Spreads the numbers over all 64 bits (SplitMix64), so unrelated perceptual hashes are far apart.
    private static ulong Mix(ulong value)
    {
        value += 0x9E37_79B9_7F4A_7C15;
        value = (value ^ (value >> 30)) * 0xBF58_476D_1CE4_E5B9;
        value = (value ^ (value >> 27)) * 0x94D0_49BB_1331_11EB;
        return value ^ (value >> 31);
    }

    // Names repeat every 10,000 items, as a camera's do.
    private static string PathOf(int number, string prefix = "IMG") => $"{number / 1000:D4}/{prefix}_{number % 10_000:D4}.jpg";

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
    private static async Task SaveAsync(LibraryTestBed bed, IEnumerable<object> rows)
    {
        await using var db = await new LibraryConnectionFactory(bed.Temporary.DatabasePath).CreateContextAsync(tracking: true, Token);
        db.AddRange(rows);
        await db.SaveChangesAsync(Token);
    }

    // The real writer's package of the whole library; a large one is put together from packages of a part of the items.
    private async Task WritePackageAsync(string path)
    {
        var ids = (await source.Library.Items.GetIdentitiesAsync(Token)).Select(identity => identity.Id).Chunk(PackagePart).ToList();
        if (ids.Count == 1)
        {
            await source.Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, path, cancellationToken: Token);
            return;
        }

        for (var i = 0; i < ids.Count; i++)
        {
            var part = i == 0 ? path : output.Combine($"part{i}{LibraryPackageFormat.Extension}");
            await source.Library.PackageWriter.WriteAsync(new LibraryPackageOptions(PackageScope.Selection, ItemIds: ids[i]), part, cancellationToken: Token);
            if (i > 0)
            {
                await AppendAsync(path, part);
            }
        }
    }

    // The parts share the folder, model and collection rows; the first part's are kept.
    private static async Task AppendAsync(string path, string part)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False;Foreign Keys=False");
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "ATTACH DATABASE $part AS part";
        command.Parameters.AddWithValue("$part", part);
        await command.ExecuteNonQueryAsync(Token);
        var copies = LibraryPackageValidator.RequiredTables.Concat(LibraryPackageValidator.CustomFieldTables)
            .Except([T.Manifest, T.Library])
            .Select(table => $"INSERT OR IGNORE INTO main.{table} SELECT * FROM part.{table};");
        command.CommandText = $"BEGIN; {string.Concat(copies)} UPDATE main.{T.Manifest} SET value = (SELECT COUNT(*) FROM main.{T.Items}) WHERE key = '{LibraryPackageFormat.ManifestKeys.ItemCount}'; COMMIT;";
        await command.ExecuteNonQueryAsync(Token);
    }

    private async Task SeedSourceAsync(int count)
    {
        var model = ModelRegistration.Create("local", "qwen-vl", "3", null, null, Now);
        await source.Library.Models.AddAsync(model, Token);
        var collection = Collection.Create("Trips", Now);
        await SaveAsync(source, [collection]);
        foreach (var numbers in Enumerable.Range(0, count).Chunk(SeedBatch))
        {
            var items = new List<MediaItem>();
            var rows = new List<object>();
            foreach (var number in numbers)
            {
                var hash = (UInt128)number + 1;
                var item = ImportTestSet.Item(
                    source.Folder.Id,
                    PathOf(number),
                    1_000_000 + number,
                    fingerprint: hash,
                    content: TierOf(number) == Tier.Fingerprint ? null : hash,
                    perceptual: Mix((ulong)number));
                items.Add(item);

                // The same for a whole group of 20 items, so every tier has each kind of metadata.
                var kind = number / 20 % 30;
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
            await SaveAsync(source, rows);
        }
    }

    private async Task SeedTargetAsync(int count)
    {
        foreach (var numbers in Enumerable.Range(0, count).Chunk(SeedBatch))
        {
            var items = new List<MediaItem>();
            var rows = new List<object>();
            foreach (var number in numbers)
            {
                var tier = TierOf(number);
                var hash = (UInt128)number + 1;
                var other = hash + 1_000_000_000;
                var size = 1_000_000L + number;
                var item = tier switch
                {
                    Tier.Content or Tier.Fingerprint =>
                        ImportTestSet.Item(target.Folder.Id, PathOf(number), size, hash, hash, Mix((ulong)number)),
                    Tier.LookAlike =>
                        ImportTestSet.Item(target.Folder.Id, PathOf(number, "SMALL"), size / 2, other, other, Mix((ulong)number) ^ 0b101),
                    Tier.Name =>
                        ImportTestSet.Item(target.Folder.Id, PathOf(number), size, other, other, Mix((ulong)other)),
                    _ =>
                        ImportTestSet.Item(target.Folder.Id, PathOf(number, "NEW"), size, other, other, Mix((ulong)other)),
                };
                items.Add(item);
                var kind = number / 20 % 30;
                if (kind % 10 == 2)
                {
                    item.MarkReviewed(ReviewOutcome.Accepted, Now.AddDays(2));
                }

                if (kind % 10 == 3)
                {
                    rows.Add(UserFieldValue.Edited(item.Id, DescriptiveField.Title, FieldValue.FromText($"Another title {number}"), Now));
                }
            }

            await target.Library.Items.AddRangeAsync(items, Token);
            await SaveAsync(target, rows);
        }
    }

    // The merge's time per pair at its start and end, and of what comes after the last pair.
    private sealed class MergeTimes(Stopwatch clock) : IProgress<int>
    {
        private readonly List<(int Done, TimeSpan At)> reports = [(0, TimeSpan.Zero)];

        public void Report(int value) => reports.Add((value, clock.Elapsed));

        public string Describe(int pairs, TimeSpan total)
        {
            var tenth = pairs / 10;
            var first = reports.First(report => report.Done >= tenth);
            var before = reports.Last(report => report.Done <= pairs - tenth);
            var last = reports[^1];
            return string.Create(
                CultureInfo.InvariantCulture,
                $"first tenth {first.At.TotalMilliseconds / Math.Max(1, first.Done):F2} ms per pair, last tenth {(last.At - before.At).TotalMilliseconds / Math.Max(1, last.Done - before.Done):F2} ms, after the last pair {(total - last.At).TotalSeconds:F1} s");
        }
    }
}
