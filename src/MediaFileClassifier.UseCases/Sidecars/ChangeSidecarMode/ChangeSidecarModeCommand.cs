using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediatR;

namespace MediaFileClassifier.UseCases.Sidecars.ChangeSidecarMode;

/// <summary>
/// Changes whether the files of an indexed folder get XMP sidecars (DNEW-565).
/// </summary>
/// <param name="FolderId">The folder.</param>
/// <param name="Mode">The choice.</param>
public sealed record ChangeSidecarModeCommand(Id<IndexedFolder> FolderId, SidecarMode Mode) : IRequest<bool>;

/// <summary>
/// Handles <see cref="ChangeSidecarModeCommand"/>. The result is false if there is no such folder.
/// </summary>
/// <param name="session">Holds the open library.</param>
/// <param name="synchronizer">Writes the sidecars.</param>
public sealed class ChangeSidecarModeCommandHandler(ILibrarySession session, SidecarSynchronizer synchronizer) : IRequestHandler<ChangeSidecarModeCommand, bool>
{
    /// <inheritdoc />
    public async Task<bool> Handle(ChangeSidecarModeCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(request.Mode))
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.Mode, "Unknown sidecar mode.");
        }

        if (session.Current is not { } library
            || await library.Folders.GetAsync(request.FolderId, cancellationToken).ConfigureAwait(false) is null)
        {
            return false;
        }

        await library.UpdateSettingsAsync(
            current => current.With(current.GetSidecarFolder(request.FolderId) with { Mode = request.Mode }), cancellationToken).ConfigureAwait(false);
        synchronizer.Request();
        return true;
    }
}
