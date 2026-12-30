using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Sidecars;
using MediatR;

namespace MediaFileClassifier.Ui.Sidecars;

/// <summary>
/// Tells the user about sidecars that couldn't be written: once per folder and problem until the library is opened again
/// (D1274).
/// </summary>
/// <param name="notifications">Shows the notice.</param>
/// <param name="localizer">The UI strings.</param>
public sealed class SidecarProblemNotifier(INotificationService notifications, Localizer localizer) : INotificationHandler<SidecarsSynchronized>
{
    private readonly Lock gate = new();
    private readonly HashSet<(Id<IndexedFolder> Folder, string Problem)> told = [];
    private WeakReference<IOpenLibrary>? library;

    /// <inheritdoc />
    public Task Handle(SidecarsSynchronized notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var news = new List<(IndexedFolder Folder, string Problem)>();
        lock (gate)
        {
            if (library is null || !library.TryGetTarget(out var last) || !ReferenceEquals(last, notification.Library))
            {
                library = new WeakReference<IOpenLibrary>(notification.Library);
                told.Clear();
            }

            foreach (var tally in notification.Folders)
            {
                (int Count, string Problem)[] problems = [(tally.ReadOnly, "Sidecars_ReadOnly"), (tally.Damaged, "Sidecars_Damaged"), (tally.Failed, "Sidecars_Failed"), (tally.IsDiskFull ? 1 : 0, "Sidecars_DiskFull")];
                news.AddRange(problems.Where(problem => problem.Count > 0 && told.Add((tally.Folder.Id, problem.Problem))).Select(problem => (tally.Folder, problem.Problem)));
            }
        }

        foreach (var (folder, problem) in news)
        {
            notifications.Notify(new Notification(localizer.Format(problem, folder.DisplayPath), NotificationSeverity.Warning)
            {
                // Another library may be opening by now.
                Library = NotificationLibrary.From(notification.Library),
            });
        }

        return Task.CompletedTask;
    }
}
