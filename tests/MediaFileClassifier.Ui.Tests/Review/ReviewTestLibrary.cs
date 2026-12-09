#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Review;

/// <summary>
/// Creates a real library in the test app's temporary folder with analysed, unreviewed items (item 0 is the newest
/// import), for the tests of the review views.
/// </summary>
internal static class ReviewTestLibrary
{
    /// <summary>
    /// Creates the library and <paramref name="count"/> indexed items that each have one completed describer run.
    /// </summary>
    /// <param name="app">The test app.</param>
    /// <param name="count">The number of items.</param>
    /// <returns>The items, newest import first.</returns>
    public static async Task<IReadOnlyList<MediaItem>> CreateAsync(TestServices app, int count)
    {
        var token = TestContext.Current.CancellationToken;
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Family", app.Root), token);
        var library = app.Services.GetRequiredService<ILibrarySession>().Current!;
        var folder = IndexedFolder.Create(library.Library.Id, Path.Combine(app.Root, "photos"), Path.Combine(app.Root, "photos"), DateTimeOffset.UtcNow);
        await library.Folders.AddAsync(folder, token);
        var model = ModelRegistration.Create("local", "clip", "1", null, 4, DateTimeOffset.UtcNow);
        await library.Models.AddAsync(model, token);
        var now = DateTimeOffset.UtcNow;
        var items = Enumerable.Range(0, count)
            .Select(index =>
            {
                var item = MediaItem.Discover(folder.Id, RelativePath.From($"i{index}.jpg"), MediaType.Image, 1, now, now, null, now.AddMinutes(-index));
                item.ChangeStatus(MediaItemStatus.Pending, now);
                item.ChangeStatus(MediaItemStatus.Indexed, now);
                return item;
            })
            .ToList();
        await library.Items.AddRangeAsync(items, token);
        foreach (var item in items)
        {
            var run = AnalysisRun.Start(item.Id, AnalyzerKeys.Describer, model, "p1", now);
            run.Complete(now);
            await library.AnalyzerStates.ApplyRunAsync(
                run,
                [AiFieldValue.For(run, DescriptiveField.Title, FieldValue.FromText("Dog"), null, now)],
                [TagAssignment.Ai(run, TagName.From("dog"), null, now)],
                1,
                AnalyzerState.Done(item.Id, AnalyzerKeys.Describer, run.Id, now),
                token);
        }

        return items;
    }
}
