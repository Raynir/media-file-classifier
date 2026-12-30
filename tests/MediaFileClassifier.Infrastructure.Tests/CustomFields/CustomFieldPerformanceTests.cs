using System.Diagnostics;
using System.Globalization;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.DataAccess.CustomFields;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Infrastructure.Tests.LibraryPackages;
using MediaFileClassifier.Infrastructure.Tests.TestSupport;
using MediaFileClassifier.Testing.Timing;

namespace MediaFileClassifier.Infrastructure.Tests.CustomFields;

/// <summary>
/// How long a change of a custom field takes that rewrites the values of many items in one transaction (DNEW-480); other
/// writes wait meanwhile. A plain run uses a small library; <c>MFC_PERF_TESTS=1</c> uses 10,000 items and asserts the
/// time. <c>MFC_CUSTOM_FIELD_BENCHMARK_ITEMS</c> sets another number, e.g. 100000; the times are in the test output.
/// </summary>
/// <remarks>Half of the items have an AI run with a title, a description and three tags, a third a user title and tags.</remarks>
[Collection(TimingTestsCollection.Name)]
public sealed class CustomFieldPerformanceTests : IAsyncLifetime
{
    private const int FullCount = 10_000;
    private const int SmallCount = 200;
    private const int SeedBatch = 2_000;

    private static readonly DateTimeOffset Now = LibraryTestBed.Start;

    private readonly Id<CustomField> place = Id<CustomField>.New();
    private readonly Id<CustomField> stars = Id<CustomField>.New();
    private LibraryTestBed bed = null!;
    private int itemCount;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ICustomFieldRepository Fields => bed.Library.CustomFields;

    public async ValueTask InitializeAsync()
    {
        bed = await LibraryTestBed.CreateAsync();
        bed.ChecksHistory = false; // The rows are written straight into the tables.
    }

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task ChangesOfAFieldThatManyItemsUse_AreFast()
    {
        var count = Environment.GetEnvironmentVariable("MFC_CUSTOM_FIELD_BENCHMARK_ITEMS") is { Length: > 0 } items
            ? int.Parse(items, CultureInfo.InvariantCulture)
            : TestPerformance.Enabled ? FullCount : SmallCount;
        itemCount = count;
        await SeedAsync(count);
        using var cores = FastCores.Use();

        await MeasureAsync("rating to number", 2.5, count, operation => UpdateAsync(stars, "Stars", CustomFieldType.Number, operation));
        var toChoice = await MeasureAsync("text to choice", 4.5, count, operation => UpdateAsync(place, "Place", CustomFieldType.Choice, operation));
        var choices = (await Fields.GetAllAsync(cancellationToken: Token)).Single(field => field.Field.Id == place).Choices;
        await MeasureAsync("rename all choices", 2.2, 0, operation => Fields.UpdateAsync(
            new CustomFieldUpdate(place, "Place", CustomFieldType.Choice, null, [.. choices.Select(choice => new CustomFieldChoiceUpdate(choice.Id, choice.Name + " x"))]),
            operation,
            CultureInfo.InvariantCulture,
            cancellationToken: Token));
        var deletion = await MeasureAsync(
            "delete the field", 3.7, count, operation => Fields.DeleteAsync(place, operation, cancellationToken: Token), MetadataOperationKind.CustomFieldDelete);
        await MeasureAsync("undo the deletion", 4.5, count, _ => Fields.UndoAsync(deletion, CultureInfo.InvariantCulture, cancellationToken: Token));
        await MeasureAsync("undo text to choice", 4.5, count, _ => Fields.UndoAsync(toChoice, CultureInfo.InvariantCulture, cancellationToken: Token));
    }

    private Task<CustomFieldChangeResult> UpdateAsync(Id<CustomField> field, string name, CustomFieldType type, MetadataOperation operation) =>
        Fields.UpdateAsync(new CustomFieldUpdate(field, name, type, null, []), operation, CultureInfo.InvariantCulture, cancellationToken: Token);

    private async Task<Id<MetadataOperation>> MeasureAsync(
        string name,
        double limitSeconds,
        int changed,
        Func<MetadataOperation, Task<CustomFieldChangeResult>> change,
        MetadataOperationKind kind = MetadataOperationKind.CustomFieldChange)
    {
        var operation = new MetadataOperation(kind);
        var clock = Stopwatch.StartNew();
        var result = await change(operation);
        var elapsed = clock.Elapsed;

        TestContext.Current.TestOutputHelper?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name}: {elapsed.TotalSeconds:0.0} s"));
        Assert.Equal(CustomFieldChangeStatus.Done, result.Status);
        if (changed > 0)
        {
            Assert.Equal(changed, result.ChangedItemIds.Count);
        }

        if (TestPerformance.Enabled)
        {
            // The limits are for 10,000 items in Release on the fast cores of the developer machine. They are below twice
            // the usual time, so a change that doubles it fails (MFC-1237). Debug takes up to four times as long.
#if DEBUG
            limitSeconds = 25;
#endif
            var limit = TimeSpan.FromSeconds(limitSeconds * Math.Max(1, itemCount / (double)FullCount));
            Assert.True(elapsed < limit, $"{name} took {elapsed.TotalSeconds:0.0} s; the limit is {limit.TotalSeconds:0.0} s.");
        }

        return operation.Id;
    }

    private async Task SeedAsync(int count)
    {
        var model = ModelRegistration.Create("local", "qwen-vl", "3", null, null, Now);
        await bed.Library.Models.AddAsync(model, Token);
        await Fields.AddAsync(new CustomField { Id = place, Name = "Place", Type = CustomFieldType.Text, CreatedAt = Now }, [], Token);
        await Fields.AddAsync(new CustomField { Id = stars, Name = "Stars", Type = CustomFieldType.Rating, CreatedAt = Now }, [], Token);
        foreach (var numbers in Enumerable.Range(0, count).Chunk(SeedBatch))
        {
            var items = new List<MediaItem>();
            var rows = new List<object>();
            foreach (var number in numbers)
            {
                var item = ImportTestSet.Item(bed.Folder.Id, $"{number / 1000}/{number}.jpg", number + 1);
                items.Add(item);
                rows.Add(CustomValue.From(item.Id, new CustomFieldEntry(place, CustomFieldValue.FromText($"Place {number % 150}"), Now)));
                rows.Add(CustomValue.From(item.Id, new CustomFieldEntry(stars, CustomFieldValue.FromRating((number % 5) + 1), Now)));
                if (number % 2 == 0)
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

                if (number % 3 == 0)
                {
                    rows.AddRange(
                        UserFieldValue.Edited(item.Id, DescriptiveField.Title, FieldValue.FromText($"My picture {number}"), Now),
                        TagAssignment.UserEdited(item.Id, TagName.From("family"), Now));
                }
            }

            await bed.Library.Items.AddRangeAsync(items, Token);
            await using var db = await new LibraryConnectionFactory(bed.Temporary.DatabasePath).CreateContextAsync(tracking: true, Token);
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            db.AddRange(rows);
            await db.SaveChangesAsync(Token);
        }

        await bed.Library.Search.RebuildAsync(cancellationToken: Token);
    }
}
