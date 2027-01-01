using System.Collections.Concurrent;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Testing.Libraries;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tests.Export;
using MediaFileClassifier.Ui.Tests.Shell;
using MediaFileClassifier.UseCases.Libraries.BackUpLibrary;
using MediatR;

namespace MediaFileClassifier.Ui.Tests.Backups;

/// <summary>
/// What the backup tests share: an open library without files, a sender whose backups are held until the test ends
/// them, and the runner over them.
/// </summary>
internal sealed class BackupBed
{
    public const string Folder = @"E:\Backups";

    public BackupBed()
    {
        Settings = new LibraryBackupSettings(SettingsService) { Documents = @"C:\Docs" };
        Runner = new LibraryBackupRunner(Sender, Notifications, Platform, Localizer, post: action => action(), session: Session, settings: Settings, clock: Clock);
    }

    public static DateTimeOffset Now { get; } = new(2026, 3, 4, 10, 30, 0, TimeSpan.Zero);

    public ManualClock Clock { get; } = new(Now);

    public Localizer Localizer { get; } = TestLocalizer.EnUs();

    public BackupSender Sender { get; } = new();

    public BackupSession Session { get; } = new();

    public FakeSettingsService SettingsService { get; } = new();

    public LibraryBackupSettings Settings { get; }

    public RecordingNotifications Notifications { get; } = new();

    public BackupPlatform Platform { get; } = new();

    public RecordingBackupDialogs Dialogs { get; } = new();

    public LibraryBackupRunner Runner { get; }

    public static IOpenLibrary Library(string name = "Photos", Domain.Libraries.Library? of = null)
    {
        var library = HeldLibrary.Intercept<IOpenLibrary>.Wrap(null!, (_, args) => args);
        var proxy = (HeldLibrary.Intercept<IOpenLibrary>)(object)library;
        proxy.Replace("get_Library", of ?? Domain.Libraries.Library.Create(name, Now));
        proxy.Replace("get_Layout", LibraryLayout.For(@"D:\Libraries", name));
        return library;
    }

    private static readonly Id<Domain.Libraries.Library> FileLibrary = Id<Domain.Libraries.Library>.New();

    public static LibraryBackupFile File(string path = @"E:\Backups\Photos.mfcbackup", long size = 2048, DateTimeOffset? at = null) =>
        new(path, size, new LibraryBackupInfo(1, FileLibrary, "Photos", at ?? Now, "1.9.0", 33, 0, 0, IsAutomatic: false, HasThumbnails: false));

    public async Task<IOpenLibrary> OpenAsync(string name = "Photos")
    {
        var library = Library(name);
        await Session.SetCurrentAsync(library);
        return library;
    }
}

internal sealed class BackupSender : FakeSender
{
    public ConcurrentQueue<HeldBackup> Backups { get; } = [];

    /// <summary>Gets or sets what answers every other request.</summary>
    public Func<object, object?> Answer { get; set; } = request => throw new NotSupportedException(request.GetType().Name);

    public HeldBackup Last => Backups.Last();

    public override Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        if (request is not BackUpLibraryCommand command)
        {
            return base.Send(request, cancellationToken);
        }

        var held = new HeldBackup(command);
        Backups.Enqueue(held);
        cancellationToken.Register(() => held.Result.TrySetCanceled(cancellationToken));
        return (Task<TResponse>)(object)held.Result.Task;
    }

    protected override object? Handle(object request) => Answer(request);
}

internal sealed class HeldBackup(BackUpLibraryCommand command)
{
    public BackUpLibraryCommand Command { get; } = command;

    // Not asynchronous continuations: ending a backup runs the runner's end before the call returns.
    public TaskCompletionSource<BackUpLibraryResult> Result { get; } = new();

    public void Succeed(DateTimeOffset? at = null) => Result.SetResult(new BackUpLibraryResult(BackupBed.File(at: at)));

    public void Fail(BackUpLibraryFailure failure, long? missing = null) => Result.SetResult(new BackUpLibraryResult(null, failure, missing));

    public void Report(LibraryBackupStage stage, double? fraction) => Command.Progress!.Report(new LibraryBackupProgress(stage, fraction));
}

internal sealed class BackupSession : ILibrarySession
{
    public event EventHandler? CurrentChanged;

    public IOpenLibrary? Current { get; private set; }

    public Task SetCurrentAsync(IOpenLibrary? library)
    {
        Current = library;
        CurrentChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }
}

internal sealed class BackupPlatform : IPlatformServices
{
    public List<FileLocation> Revealed { get; } = [];

    public FolderHandle? Picked { get; set; }

    public Exception? RevealError { get; set; }

    public IAppPaths Paths => throw new NotSupportedException();

    public bool CanRevealInFileExplorer { get; set; } = true;

    public Task<FolderHandle?> PickFolderAsync(string title, CancellationToken cancellationToken = default) => Task.FromResult(Picked);

    public Task<IReadOnlyList<FileLocation>> PickFilesAsync(FilePickerRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task RevealInFileExplorerAsync(FileLocation location, CancellationToken cancellationToken = default)
    {
        Revealed.Add(location);
        return RevealError is null ? Task.CompletedTask : Task.FromException(RevealError);
    }

    public Task OpenWithDefaultAppAsync(FileLocation location, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public IDisposable KeepScreenOn() => new MemoryStream();
}

internal sealed class RecordingBackupDialogs : IBackupDialogs
{
    public List<string> Shown { get; } = [];

    public Task ShowBackUpAsync()
    {
        Shown.Add("back-up");
        return Task.CompletedTask;
    }

    public Task ShowRestoreAsync()
    {
        Shown.Add("restore");
        return Task.CompletedTask;
    }

    public Task ShowUndoRestoreAsync(string restoreId)
    {
        Shown.Add("undo " + restoreId);
        return Task.CompletedTask;
    }

    public Task ShowRestoreAsNewAsync(string? backupPath)
    {
        Shown.Add("restore-as-new " + backupPath);
        return Task.CompletedTask;
    }
}
