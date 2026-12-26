using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Libraries.BackUpLibrary;
using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;

namespace MediaFileClassifier.Ui.Backups;

/// <summary>
/// How a library's last automatic backup ended, for Settings. A cancelled one isn't remembered.
/// </summary>
/// <param name="At">When it ended.</param>
/// <param name="Folder">Where it went, or should have gone.</param>
/// <param name="Failure">Why it failed, or <see langword="null"/> when it was made.</param>
/// <param name="MissingBytes">How much space was missing, when known.</param>
public sealed record AutomaticBackupResult(DateTimeOffset At, string Folder, BackUpLibraryFailure? Failure = null, long? MissingBytes = null);

/// <summary>
/// Says that an automatic backup ended.
/// </summary>
/// <param name="library">The library as it was open when the backup started.</param>
/// <param name="outcome">How it ended.</param>
/// <param name="failure">Why it failed, or <see langword="null"/>.</param>
/// <param name="folder">Where it went, or should have gone.</param>
public sealed class AutomaticBackupEndedEventArgs(IOpenLibrary library, AutomaticBackupOutcome outcome, BackUpLibraryFailure? failure, string folder) : EventArgs
{
    /// <summary>Gets the library as it was open when the backup started.</summary>
    public IOpenLibrary Library { get; } = library;

    /// <summary>Gets how it ended.</summary>
    public AutomaticBackupOutcome Outcome { get; } = outcome;

    /// <summary>Gets why it failed.</summary>
    public BackUpLibraryFailure? Failure { get; } = failure;

    /// <summary>Gets where it went, or should have gone.</summary>
    public string Folder { get; } = folder;
}
