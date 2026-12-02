using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.DataAccess.Search.Filters;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;

namespace MediaFileClassifier.Infrastructure.Tests.Search;

/// <summary>
/// The review state filter (E08-S01-T05, D625): each state returns exactly the matching items, several states are
/// combined with OR, and a state works together with another filter.
/// </summary>
public sealed class ReviewStateFilterTests(ReviewStateFilterTests.Library library) : IClassFixture<ReviewStateFilterTests.Library>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string[], string[]> Cases() => new()
    {
        { [ReviewStateFilter.Unreviewed], ["unreviewed-1", "unreviewed-2"] },
        { [ReviewStateFilter.Accepted], ["accepted"] },
        { [ReviewStateFilter.Edited], ["edited"] },
        { [ReviewStateFilter.Rejected], ["rejected"] },
        { [ReviewStateFilter.Accepted, ReviewStateFilter.Edited], ["accepted", "edited"] },
        { [ReviewStateFilter.Unreviewed, ReviewStateFilter.Rejected], ["rejected", "unreviewed-1", "unreviewed-2"] },
        { [ReviewStateFilter.Unreviewed, ReviewStateFilter.Accepted, ReviewStateFilter.Edited, ReviewStateFilter.Rejected], ["accepted", "edited", "rejected", "unreviewed-1", "unreviewed-2"] },

        // Values ignore case; unknown ones (e.g. from a newer version) are ignored, and a value with none known matches nothing.
        { ["EDITED", "someday"], ["edited"] },
        { ["someday"], [] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task ReviewStateFilter_KeepsExactlyTheItemsInThoseStates(string[] values, string[] expected)
    {
        var names = await library.SearchAsync(new MultiSelectValue(values));

        Assert.Equal(expected, names);
    }

    [Fact]
    public async Task ReviewStateFilter_OffersFourStates_InTheOrderOfTheReviewFlow()
    {
        var options = await new ReviewStateFilter().GetOptionsAsync(null, Token);

        Assert.Equal([ReviewStateFilter.Unreviewed, ReviewStateFilter.Accepted, ReviewStateFilter.Edited, ReviewStateFilter.Rejected], options.Select(option => option.Value));
        Assert.Equal(["Filter_Review_Unreviewed", "Filter_Review_Accepted", "Filter_Review_Edited", "Filter_Review_Rejected"], options.Select(option => option.DisplayNameKey));
    }

    /// <summary>
    /// Two unreviewed items with AI results, one unreviewed item without, and one each of Accepted, Edited and Rejected.
    /// </summary>
    public sealed class Library : IAsyncLifetime
    {
        private readonly Dictionary<Id<MediaItem>, string> names = [];

        private SearchTestBed bed = null!;

        public async Task<string[]> SearchAsync(FilterValue value)
        {
            var filter = new SearchFilter { Conditions = [new FilterCondition(new ReviewStateFilter(), value)] };
            var results = await bed.SearchAsync(new SearchQuery { Filter = filter });
            return [.. results.Hits.Select(hit => names[hit.ItemId]).Order(StringComparer.Ordinal)];
        }

        public async ValueTask InitializeAsync()
        {
            bed = await SearchTestBed.CreateAsync();
            await AddAsync("unreviewed-1", null, analysed: true);
            await AddAsync("unreviewed-2", null, analysed: true);

            // Nothing to review: it isn't in the queue, so it has no state to filter by (D623).
            await AddAsync("unanalysed", null);
            await AddAsync("accepted", ReviewOutcome.Accepted);
            await AddAsync("edited", ReviewOutcome.Edited);
            await AddAsync("rejected", ReviewOutcome.Rejected);
        }

        public ValueTask DisposeAsync() => bed.DisposeAsync();

        private async Task AddAsync(string name, ReviewOutcome? outcome, bool analysed = false)
        {
            var item = await bed.AddItemAsync(
                names.Count + 1,
                configure: item =>
                {
                    item.ChangeStatus(MediaItemStatus.Pending, LibraryTestBed.Start);
                    item.ChangeStatus(MediaItemStatus.Indexed, LibraryTestBed.Start);
                    if (outcome is { } value)
                    {
                        item.MarkReviewed(value, LibraryTestBed.Start);
                    }
                });
            names[item.Id] = name;
            if (analysed)
            {
                var run = AnalysisRun.Start(item.Id, AnalyzerKeys.Describer, bed.Library.Model, "p1", LibraryTestBed.Start);
                run.Complete(LibraryTestBed.Start);
                await bed.Library.Library.AnalyzerStates.ApplyRunAsync(
                    run,
                    [AiFieldValue.For(run, DescriptiveField.Title, FieldValue.FromText("Dog"), null, LibraryTestBed.Start)],
                    [],
                    1,
                    AnalyzerState.Done(item.Id, AnalyzerKeys.Describer, run.Id, LibraryTestBed.Start),
                    Token);

                // The run's first application is a change, so a reviewed item would go back; these are unreviewed anyway.
            }
        }
    }
}
