using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Review.CompareRuns;

/// <summary>
/// Gets the re-analysis comparison of an item (E08-S06-T01): previous AI run, new AI run and user value per field, and
/// the tags the new run added or dropped.
/// </summary>
/// <param name="ItemId">The item.</param>
public sealed record GetRunComparisonQuery(Id<MediaItem> ItemId) : IRequest<RunComparisonView?>;

/// <summary>
/// An item's re-analysis comparison, with the model names for the run headers.
/// </summary>
/// <param name="ItemId">The item.</param>
/// <param name="Comparison">The comparison.</param>
/// <param name="ModelNames">Names of the models the runs used.</param>
/// <param name="RetainedPreviousRuns">How many previous runs the library keeps, for approving a staged run.</param>
public sealed record RunComparisonView(
    Id<MediaItem> ItemId,
    RunComparison Comparison,
    IReadOnlyDictionary<Id<ModelRegistration>, string> ModelNames,
    int RetainedPreviousRuns = 0)
{
    /// <summary>
    /// Gets the name of a run's model, or its ID when the model is no longer registered.
    /// </summary>
    /// <param name="run">The run.</param>
    /// <returns>The model name.</returns>
    public string ModelName(AnalysisRun run)
    {
        ArgumentNullException.ThrowIfNull(run);

        return ModelNames.TryGetValue(run.ModelId, out var name) ? name : run.ModelId.ToString();
    }
}

/// <summary>
/// Handles <see cref="GetRunComparisonQuery"/> for the open library.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class GetRunComparisonQueryHandler(ILibrarySession session) : IRequestHandler<GetRunComparisonQuery, RunComparisonView?>
{
    /// <inheritdoc />
    /// <returns>The comparison, or <see langword="null"/> when no library is open or the item has no active AI run.</returns>
    public async Task<RunComparisonView?> Handle(GetRunComparisonQuery request, CancellationToken cancellationToken)
    {
        if (session.Current is not { } library)
        {
            return null;
        }

        var metadata = await library.Metadata.GetAsync(request.ItemId, cancellationToken).ConfigureAwait(false);
        if (metadata.CompareRuns() is not { } comparison)
        {
            return null;
        }

        var models = await library.Models.GetAllAsync(cancellationToken).ConfigureAwait(false);
        return new RunComparisonView(request.ItemId, comparison, models.ToDictionary(model => model.Id, model => model.ModelName), library.Library.Settings.RetainedPreviousRuns);
    }
}
