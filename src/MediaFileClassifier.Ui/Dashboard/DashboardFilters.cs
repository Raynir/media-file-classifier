using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.UseCases.Search.Filters;
using MediaFileClassifier.UseCases.Search.Query;

namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// The filters that tiles and rows open the media browser with. Each counts the same items as its figure (D1359).
/// </summary>
public static class DashboardFilters
{
    /// <summary>
    /// Gets the filter for items whose file is gone.
    /// </summary>
    public static FilterState Missing { get; } = Status("missing");

    /// <summary>
    /// Gets the filter for indexed items.
    /// </summary>
    public static FilterState Indexed { get; } = Status("indexed");

    /// <summary>
    /// Gets the filter for items that wait to be processed, discovered or queued.
    /// </summary>
    public static FilterState Pending { get; } = Status("pending");

    /// <summary>
    /// Makes the filter for one media type.
    /// </summary>
    /// <param name="type">The media type.</param>
    /// <returns>The filter.</returns>
    public static FilterState Of(MediaType type) => FilterState.Empty.Set(QueryFilterIds.MediaType, new MultiSelectValue([type.ToString()]));

    private static FilterState Status(string value) => FilterState.Empty.Set(QueryFilterIds.Status, new MultiSelectValue([value]));
}
