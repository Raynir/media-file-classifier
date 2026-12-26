using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Libraries.RestoreLibrary;

/// <summary>
/// Checks a file the user wants to restore, before anything is changed (MFC-365): what it is, whether it's sound, and
/// where it can go. It takes the same files as <see cref="RestoreLibraryFromBackupCommand"/>.
/// </summary>
/// <param name="Path">Full path of the file.</param>
/// <param name="Progress">Receives the part checked, 0 to 1, on a background thread, or <c>null</c>.</param>
public sealed record CheckLibraryBackupQuery(string Path, IProgress<double>? Progress = null) : IRequest<LibraryBackupCheck>;

/// <summary>
/// What <see cref="CheckLibraryBackupQuery"/> found. Everything but the state is there only as far as it could be read.
/// </summary>
/// <param name="State">
/// Whether it can be restored. <see cref="RestoreSourceState.NotReadable"/> is a file that can't be read now, e.g. because
/// it's gone or another program uses it; that doesn't say it's damaged.
/// </param>
public sealed record LibraryBackupCheck(RestoreSourceState State)
{
    /// <summary>
    /// Gets the library it's of.
    /// </summary>
    public Id<Library>? LibraryId { get; init; }

    /// <summary>
    /// Gets the library's name when it was made.
    /// </summary>
    public string? LibraryName { get; init; }

    /// <summary>
    /// Gets when it was made.
    /// </summary>
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>
    /// Gets the items in it, or <c>null</c> for the app's own copies.
    /// </summary>
    public int? ItemCount { get; init; }

    /// <summary>
    /// Gets a value indicating whether it's of the open library, which it can replace. Any other can only be restored as a
    /// new library (<see cref="RestoreLibraryAsNewCommand"/>).
    /// </summary>
    public bool IsOpenLibrary { get; init; }

    /// <summary>
    /// Gets a value indicating whether an older version of the app made it, so it's updated when it opens.
    /// </summary>
    public bool NeedsUpdate { get; init; }

    /// <summary>
    /// Gets the room a restore needs.
    /// </summary>
    public long RequiredBytes { get; init; }

    /// <summary>
    /// Gets how much more room the open library's drive needs, or <c>null</c> when there is enough, the free space isn't
    /// known, or it's a backup of another library.
    /// </summary>
    public long? MissingBytes { get; init; }

    /// <summary>
    /// Gets the folder of the library when it isn't open but is on this computer already, so it isn't restored as a new
    /// one but opened and restored there. When it doesn't open, <see cref="RestoreLibraryAsNewCommand.AllowSecondCopy"/> helps.
    /// </summary>
    public string? ExistingLibraryDirectory { get; init; }
}

/// <summary>
/// Handles <see cref="CheckLibraryBackupQuery"/>.
/// </summary>
/// <param name="files">Reads the file.</param>
/// <param name="session">The open library.</param>
/// <param name="settings">App settings, with the recent libraries.</param>
/// <param name="store">Reads which library a folder holds.</param>
/// <param name="logger">Logger.</param>
public sealed class CheckLibraryBackupQueryHandler(
    ILibraryRestoreFiles files,
    ILibrarySession session,
    ISettingsService settings,
    ILibraryStore store,
    ILogger<CheckLibraryBackupQueryHandler> logger) : IRequestHandler<CheckLibraryBackupQuery, LibraryBackupCheck>
{
    /// <inheritdoc />
    public async Task<LibraryBackupCheck> Handle(CheckLibraryBackupQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        RestoreSource source;
        var open = session.Current;
        var isOpenLibrary = false;
        try
        {
            source = await files.IdentifyAsync(request.Path, cancellationToken).ConfigureAwait(false);
            if (source.State == RestoreSourceState.Ok)
            {
                // The room it needs depends on what the library it replaces has already.
                isOpenLibrary = open is not null && source.LibraryId == open.Library.Id;
                source = await files.InspectAsync(request.Path, isOpenLibrary ? open!.Layout : null, request.Progress, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Couldn't read the backup {BackupPath}", request.Path);
            return new LibraryBackupCheck(RestoreSourceState.NotReadable);
        }

        if (source.State != RestoreSourceState.Ok)
        {
            logger.LogWarning("The backup {BackupPath} can't be restored: {State}, {Problem}", request.Path, source.State, source.Problem);
        }

        return new LibraryBackupCheck(source.State)
        {
            LibraryId = source.LibraryId,
            LibraryName = source.LibraryName,
            CreatedAt = source.CreatedAt,
            ItemCount = source.ItemCount,
            IsOpenLibrary = isOpenLibrary,
            NeedsUpdate = source.State == RestoreSourceState.Ok && source.SchemaVersion < Library.CurrentSchemaVersion,
            RequiredBytes = source.RequiredBytes,
            MissingBytes = isOpenLibrary && source.FreeBytes < source.RequiredBytes ? source.RequiredBytes - source.FreeBytes : null,
            ExistingLibraryDirectory = source is { State: RestoreSourceState.Ok, LibraryId: { } id } && !isOpenLibrary
                ? await KnownLibraries.FindAsync(id, session, settings, store, cancellationToken).ConfigureAwait(false)
                : null,
        };
    }
}
