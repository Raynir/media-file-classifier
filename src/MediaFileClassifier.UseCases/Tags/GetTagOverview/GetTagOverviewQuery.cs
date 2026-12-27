using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.Tags.GetTagOverview;

/// <summary>
/// Gets every tag of the open library with its counts by source (E07-S05-T01), most used first. Searching, filtering and
/// sorting the list need no other query.
/// </summary>
public sealed record GetTagOverviewQuery : IRequest<IReadOnlyList<TagUsage>>;

/// <summary>
/// Handles <see cref="GetTagOverviewQuery"/>.
/// </summary>
/// <param name="session">The open library.</param>
public sealed class GetTagOverviewQueryHandler(ILibrarySession session) : IRequestHandler<GetTagOverviewQuery, IReadOnlyList<TagUsage>>
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<TagUsage>> Handle(GetTagOverviewQuery request, CancellationToken cancellationToken) =>
        session.Current is { } library ? await library.Tags.GetOverviewAsync(cancellationToken).ConfigureAwait(false) : [];
}
