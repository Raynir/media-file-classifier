using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Review;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MediaFileClassifier.Infrastructure.Tests.Review;

/// <summary>
/// The schema 24 backfill of <c>media_item.lowest_confidence</c> (E08-S05-T03): a library upgraded from schema 23 orders
/// the queue by confidence from the scores it already holds.
/// </summary>
public sealed class ReviewConfidenceMigrationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Upgrade_FromSchema23_FillsTheLowestConfidenceOfExistingItems()
    {
        await using var bed = await LibraryTestBed.CreateAsync();
        var scored = await AddAsync(bed, 1, titleConfidence: 0.3, tagConfidence: 0.7);
        var lower = await AddAsync(bed, 2, titleConfidence: null, tagConfidence: 0.1);
        var unscored = await AddAsync(bed, 3, titleConfidence: null, tagConfidence: null);
        var edited = await AddAsync(bed, 4, titleConfidence: 0.05, tagConfidence: null);
        await bed.Library.Metadata.UpdateAsync(edited.Id, metadata => metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("Mine"), bed.Clock.Tick()), Token);
        await bed.Library.DisposeAsync();

        // Back to schema 23: the column goes, the scored rows stay.
        using var probe = new DesignTimeLibraryDbContextFactory().CreateDbContext([]);
        var migrations = probe.Database.GetMigrations().ToList();
        await using (var db = await new LibraryConnectionFactory(bed.Temporary.DatabasePath).CreateContextAsync(cancellationToken: Token))
        {
            await db.GetService<IMigrator>().MigrateAsync(migrations[migrations.FindIndex(name => name.EndsWith("_ReviewConfidenceOrder", StringComparison.Ordinal)) - 1], cancellationToken: Token);
        }

        bed.ReleaseConnections();
        await bed.OpenAgainAsync();

        var page = await bed.Library.ReviewQueue.GetPageAsync(ReviewQueueScope.Library, ReviewQueueOrder.LowestConfidenceFirst, null, 10, Token);

        // 0.1 (lower), 0.3 (scored); the edited title's 0.05 doesn't count, so edited and unscored follow, newest first.
        Assert.Equal([lower.Id, scored.Id, edited.Id, unscored.Id], page.Select(position => position.ItemId));
        Assert.Equal([0.1, 0.3], page.Take(2).Select(position => position.Confidence));
    }

    private static async Task<MediaItem> AddAsync(LibraryTestBed bed, int number, double? titleConfidence, double? tagConfidence)
    {
        var at = LibraryTestBed.Start.AddMinutes(number);
        var item = MediaItem.Discover(bed.Folder.Id, RelativePath.From($"album/IMG_{number:D5}.jpg"), MediaType.Image, 1000, at, at, (UInt128)number, at);
        item.ChangeStatus(MediaItemStatus.Pending, at);
        item.ChangeStatus(MediaItemStatus.Indexed, at);
        await bed.Library.Items.AddAsync(item, Token);

        var run = AnalysisRun.Start(item.Id, AnalyzerKeys.Describer, bed.Model, "p1", bed.Clock.Tick());
        run.Complete(bed.Clock.Tick());
        var now = bed.Clock.GetUtcNow();
        await bed.Library.AnalyzerStates.ApplyRunAsync(
            run,
            [AiFieldValue.For(run, DescriptiveField.Title, FieldValue.FromText("Dog"), titleConfidence, now)],
            [TagAssignment.Ai(run, TagName.From("dog"), tagConfidence, now)],
            1,
            AnalyzerState.Done(item.Id, AnalyzerKeys.Describer, run.Id, now),
            Token);
        return item;
    }
}
