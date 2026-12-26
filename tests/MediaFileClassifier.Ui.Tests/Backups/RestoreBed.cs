using System.Collections.Concurrent;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Testing.Platform;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.ViewModels.Backups;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;
using MediatR;

namespace MediaFileClassifier.Ui.Tests.Backups;

/// <summary>
/// The Restore window over scripted answers. A restore is held until the test ends it.
/// </summary>
internal sealed class RestoreBed
{
    public RestoreBed() => Bed.Sender.Answer = Answer;

    public BackupBed Bed { get; } = new();

    public RestorableBackupList List { get; set; } = new(true,
        [new RestorableBackup(@"E:\Backups\a.mfcbackup", RestorableBackupKind.Manual, BackupBed.Now, 2048) { ItemCount = 3 }]);

    public Func<CheckLibraryBackupQuery, object> Check { get; set; } =
        _ => new LibraryBackupCheck(RestoreSourceState.Ok) { IsOpenLibrary = true };

    public LeaveLibraryStatus? Leaving { get; set; }

    /// <summary>Gets the restores and undos sent, with the result each waits for.</summary>
    public ConcurrentQueue<(object Request, TaskCompletionSource<RestoreFromBackupResult> Result, CancellationToken Token)> Restores { get; } = [];

    public RestoreActivity Activity { get; } = new();

    public UnsavedChangesGuard Unsaved { get; private set; } = null!;

    public FakeFileDialogs Files { get; } = new();

    public FakeTextClipboard Clipboard { get; } = new();

    public bool Closed { get; private set; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async Task<RestoreLibraryViewModel> OpenAsync(string name = "Photos")
    {
        await Bed.OpenAsync(name);
        var window = Create();
        await window.InitializeAsync(Token);
        return window;
    }

    public RestoreLibraryViewModel Create()
    {
        Unsaved = new UnsavedChangesGuard(Bed.Localizer);
        var window = new RestoreLibraryViewModel(
            new HeldSender(this),
            Bed.Session,
            Bed.Settings,
            Unsaved,
            Activity,
            Bed.Notifications,
            Files,
            Bed.Platform,
            Clipboard,
            Bed.Localizer,
            post: action => action());
        window.CloseRequested += (_, _) => Closed = true;
        return window;
    }

    /// <summary>Starts the restore and waits until it was sent.</summary>
    public async Task<Task> RestoreAsync(RestoreLibraryViewModel window)
    {
        var sent = Restores.Count;
        var run = window.RestoreCommand.ExecuteAsync(null);
        await TestWait.UntilAsync(() => Restores.Count > sent, () => "the restore wasn't sent");
        return run;
    }

    private object? Answer(object request) => request switch
    {
        GetRestorableBackupsQuery => List,
        CheckLibraryBackupQuery check => Check(check),
        GetLeaveLibraryStatusQuery => Leaving,
        _ => throw new NotSupportedException(request.GetType().Name),
    };

    private sealed class HeldSender(RestoreBed restore) : Testing.UseCases.FakeSender
    {
        public override Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is not (RestoreLibraryFromBackupCommand or UndoLibraryRestoreCommand))
            {
                return restore.Bed.Sender.Send(request, cancellationToken);
            }

            var result = new TaskCompletionSource<RestoreFromBackupResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() => result.TrySetCanceled(cancellationToken));
            restore.Restores.Enqueue((request, result, cancellationToken));
            return (Task<TResponse>)(object)result.Task;
        }
    }
}
