using MediatR;

namespace MediaFileClassifier.UseCases.Libraries.LeaveLibrary;

/// <summary>
/// Gets what would happen to the open library's work if it closed now (E02-S08-T02). Changes nothing.
/// </summary>
public sealed record GetLeaveLibraryStatusQuery : IRequest<LeaveLibraryStatus?>;

/// <summary>
/// Handles <see cref="GetLeaveLibraryStatusQuery"/>.
/// </summary>
/// <param name="switcher">Knows the work of the open library.</param>
public sealed class GetLeaveLibraryStatusQueryHandler(LibrarySwitcher switcher) : IRequestHandler<GetLeaveLibraryStatusQuery, LeaveLibraryStatus?>
{
    /// <inheritdoc />
    public Task<LeaveLibraryStatus?> Handle(GetLeaveLibraryStatusQuery request, CancellationToken cancellationToken) =>
        switcher.GetStatusAsync(cancellationToken);
}
