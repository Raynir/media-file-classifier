using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.UseCases.Common.Notifications;

namespace MediaFileClassifier.Ui.Tests.Updates;

// Fakes of the update restart's collaborators, shared by the restart and the update card tests.
internal sealed class CountingJobs : IJobSystem
{
    public int Pending { get; set; }

    public Exception? Failure { get; set; }

    public IJobScheduler? Current => null;

    public Task<IJobScheduler> StartAsync(IOpenLibrary library, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task StopAsync() => Task.CompletedTask;

    public Task<int> CountPendingAsync(CancellationToken cancellationToken = default)
        => Failure is { } failure ? Task.FromException<int>(failure) : Task.FromResult(Pending);
}

internal sealed class RecordingExit : IAppExit
{
    public int Exits { get; private set; }

    public bool Quits { get; set; } = true;

    public Exception? Failure { get; set; }

    public Task<bool> ConfirmLeaveAsync() => Task.FromResult(true);

    public Task<bool> ExitAsync()
    {
        Exits++;
        return Failure is { } failure ? Task.FromException<bool>(failure) : Task.FromResult(Quits);
    }
}

internal sealed class RecordingNotifications : INotificationService
{
    public List<Notification> Sent { get; } = [];

    public void Notify(Notification notification) => Sent.Add(notification);
}
