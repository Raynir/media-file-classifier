using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;

namespace MediaFileClassifier.UseCases.Common.Notifications;

/// <summary>
/// The library a notification is about.
/// </summary>
/// <param name="Id">Its ID, which names its history.</param>
/// <param name="Directory">The folder it was in when the notification was raised.</param>
public sealed record NotificationLibrary(Id<Library> Id, string Directory)
{
    /// <summary>
    /// Describes an open library.
    /// </summary>
    /// <param name="library">The library, or <see langword="null"/>.</param>
    /// <returns>The library, or <see langword="null"/> for none.</returns>
    public static NotificationLibrary? From(IOpenLibrary? library) =>
        library is null ? null : new NotificationLibrary(library.Library.Id, library.Layout.RootDirectory);
}

/// <summary>
/// A notification in the history (E15-S02).
/// </summary>
/// <param name="Id">Its ID. It finds the entry later, also after a restart.</param>
/// <param name="Library">The library it belongs to, or <see langword="null"/> for the app's own.</param>
/// <param name="At">When it was raised.</param>
/// <param name="Severity">How important it is.</param>
/// <param name="Message">The text as it was shown.</param>
/// <param name="IsRead">Whether the user has read it (D1347).</param>
/// <param name="Actions">Its buttons that can still be used: all of them in the run that raised it, the lasting ones later
/// (D1348), none once the notification was taken back.</param>
public sealed record NotificationEntry(
    Guid Id,
    NotificationLibrary? Library,
    DateTimeOffset At,
    NotificationSeverity Severity,
    string Message,
    bool IsRead,
    IReadOnlyList<NotificationAction> Actions);
