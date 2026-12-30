using System.Collections.Concurrent;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Testing.Platform;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Setup;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.ViewModels.Backups;
using MediaFileClassifier.Ui.ViewModels.Setup;
using MediaFileClassifier.UseCases.Libraries;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;
using MediaFileClassifier.UseCases.Libraries.ValidateLibraryLocation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Backups;

public sealed class RestoreAsNewLibraryViewModelTests
{
    private const string Backup = @"E:\Backups\work.mfcbackup";

    private readonly BackupBed bed = new();
    private readonly ConcurrentQueue<(RestoreLibraryAsNewCommand Request, TaskCompletionSource<RestoreLibraryAsNewResult> Result)> restores = [];
    private readonly ConcurrentQueue<string> opened = [];
    private readonly FakeFileDialogs files = new();
    private readonly RestoreActivity activity = new();
    private LibraryBackupCheck check = new(RestoreSourceState.Ok) { LibraryName = "Work archive", ItemCount = 12, RequiredBytes = 1024 };
    private LibraryOpenError? openError;
    private bool closed;

    public RestoreAsNewLibraryViewModelTests() => bed.Sender.Answer = request => request switch
    {
        CheckLibraryBackupQuery => check,
        ValidateLibraryLocationQuery => null,
        GetLeaveLibraryStatusQuery => null,
        OpenLibraryCommand open => Open(open.LibraryDirectory),
        _ => throw new NotSupportedException(request.GetType().Name),
    };

    [Fact]
    public Task TheApp_CanMakeTheWindow() => TestApp.RunAsync(async () =>
    {
        await using var app = TestServices.Build(fullStack: true, services => services.AddSingleton<IFileDialogs>(files));

        Assert.NotNull(app.Services.GetRequiredService<RestoreAsNewLibraryViewModel>());
    });

    [Fact]
    public Task Restore_ANewLibrary_SaysItIsOpenAndCloses() => TestApp.RunAsync(async () =>
    {
        var window = await OpenAsync();

        Assert.True(window.IsForm);
        Assert.Equal("Work archive", window.Fields.Name);
        Assert.StartsWith("Backup of Work archive · ", window.Heading, StringComparison.Ordinal);
        var run = await RestoreAsync(window);
        var (request, result) = Assert.Single(restores);
        Assert.Equal((Backup, "Work archive", false), (request.BackupPath, request.Name, request.AllowSecondCopy));
        Assert.False(activity.Finished.IsCompleted);
        Assert.True(window.IsRunning);

        result.SetResult(new RestoreLibraryAsNewResult(Failure: null));
        await run;

        Assert.True(closed);
        Assert.True(activity.Finished.IsCompleted);
        var toast = Assert.Single(bed.Notifications.Sent);
        Assert.Equal("Work archive was restored and is open.", toast.Message);
        Assert.True(toast.IsKept);
    });

    [Fact]
    public Task Existing_IsOfferedToOpen_AndCloses() => TestApp.RunAsync(async () =>
    {
        check = check with { ExistingLibraryDirectory = @"D:\Libraries\Work archive.mfc" };
        var window = await OpenAsync();

        Assert.True(window.IsAlreadyHere);
        Assert.Equal(@"Work archive is already on this computer, in D:\Libraries.", window.Message);
        await window.OpenExistingCommand.ExecuteAsync(null);

        Assert.Equal([@"D:\Libraries\Work archive.mfc"], opened);
        Assert.True(closed);
    });

    [Fact]
    public Task Existing_ThatDoesNotOpen_OffersASecondCopy() => TestApp.RunAsync(async () =>
    {
        check = check with { ExistingLibraryDirectory = @"D:\Libraries\Work archive.mfc" };
        openError = LibraryOpenError.NotWritable;
        var window = await OpenAsync();

        await window.OpenExistingCommand.ExecuteAsync(null);

        Assert.False(closed);
        Assert.True(window.IsForm);
        Assert.Equal("Work archive (restored)", window.Fields.Name);
        Assert.Equal(
            @"Work archive couldn't be opened. You can restore this backup as a new library; the one in D:\Libraries stays as it is."
                + " " + bed.Localizer.Get("LibraryOpenError_NotWritable"),
            window.SecondCopyMessage);
        Assert.Equal(window.SecondCopyMessage, window.Announcement);

        var run = await RestoreAsync(window);
        var (request, result) = Assert.Single(restores);
        Assert.True(request.AllowSecondCopy);
        result.SetResult(new RestoreLibraryAsNewResult(Failure: null));
        await run;
    });

    [Theory]
    [InlineData(RestoreSourceState.Damaged, "The backup file is damaged.")]
    [InlineData(RestoreSourceState.NewerVersion, "This backup was made by a newer version of the app. Update the app to restore it.")]
    public Task AFileThatCanNotBeRestored_SaysWhy_AndAnotherCanBeChosen(RestoreSourceState state, string message) => TestApp.RunAsync(async () =>
    {
        check = new LibraryBackupCheck(state);
        var window = await OpenAsync();

        Assert.True(window.IsProblem);
        Assert.Equal(message, window.Message);

        check = new LibraryBackupCheck(RestoreSourceState.Ok) { LibraryName = "Other" };
        files.OpenPath = @"E:\Backups\other.mfcbackup";
        await window.ChooseAnotherCommand.ExecuteAsync(null);

        Assert.True(window.IsForm);
        Assert.Equal("Other", window.Fields.Name);
    });

    [Fact]
    public Task AFailedRestore_SaysWhy() => TestApp.RunAsync(async () =>
    {
        var window = await OpenAsync();
        var run = await RestoreAsync(window);

        Assert.Single(restores).Result.SetResult(new RestoreLibraryAsNewResult(RestoreLibraryAsNewFailure.Other));
        await run;

        Assert.True(window.IsFailed);
        Assert.False(closed);
        Assert.False(window.HasLeftOver);
        Assert.True(activity.Finished.IsCompleted);
    });

    [Theory]
    [InlineData(RestoreLibraryAsNewFailure.NoSpace)]
    [InlineData(RestoreLibraryAsNewFailure.FileTooLarge)]
    [InlineData(RestoreLibraryAsNewFailure.NotWritable)]
    public Task AFailureAnotherFolderSolves_ComesBackToTheForm(RestoreLibraryAsNewFailure failure) => TestApp.RunAsync(async () =>
    {
        var window = await OpenAsync();
        var run = await RestoreAsync(window);

        Assert.Single(restores).Result.SetResult(new RestoreLibraryAsNewResult(failure));
        await run;

        Assert.True(window.IsForm);
        Assert.NotNull(window.Fields.Error);
        Assert.Equal(window.Fields.Error, window.Announcement);
    });

    [Fact]
    public Task ABackupOfTheOpenLibrary_SaysItIsHere_WithoutOfferingToOpenIt() => TestApp.RunAsync(async () =>
    {
        await bed.OpenAsync("Work archive");
        check = check with { IsOpenLibrary = true };

        var window = await OpenAsync();

        Assert.True(window.IsAlreadyHere);
        Assert.False(window.CanOpenExisting);
        Assert.Equal(@"Work archive is already on this computer, in D:\Libraries.", window.Message);
    });

    [Fact]
    public Task ATakenName_ComesBackToTheForm() => TestApp.RunAsync(async () =>
    {
        var window = await OpenAsync();
        var run = await RestoreAsync(window);

        Assert.Single(restores).Result.SetResult(
            new RestoreLibraryAsNewResult(RestoreLibraryAsNewFailure.Location) { LocationError = LibraryLocationError.AlreadyExists });
        await run;

        Assert.True(window.IsForm);
        Assert.NotNull(window.Fields.Error);
    });

    [Fact]
    public Task ACancelledUnpacking_ComesBackToTheForm() => TestApp.RunAsync(async () =>
    {
        var window = await OpenAsync();
        var run = await RestoreAsync(window);

        window.CloseCommand.Execute(null);
        Assert.False(closed);
        window.CancelRestoreCommand.Execute(null);
        await run;

        Assert.True(window.IsForm);
        Assert.True(activity.Finished.IsCompleted);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ASuccess_WhileTheSetupWizardShows_EndsItAsSkipSetupDoes(bool openExisting) => TestApp.RunAsync(async () =>
    {
        if (openExisting)
        {
            check = check with { ExistingLibraryDirectory = @"D:\Libraries\Work archive.mfc" };
        }

        var wizard = OpenWizard();
        var window = await OpenAsync(wizard);
        if (openExisting)
        {
            await window.OpenExistingCommand.ExecuteAsync(null);
        }
        else
        {
            var run = await RestoreAsync(window);
            Assert.Single(restores).Result.SetResult(new RestoreLibraryAsNewResult(Failure: null));
            await run;
        }

        Assert.Null(wizard.Current);
        Assert.True(wizard.IsCompleted);
    });

    [Fact]
    public Task AFailedRestore_LeavesTheSetupWizard() => TestApp.RunAsync(async () =>
    {
        var wizard = OpenWizard();
        var window = await OpenAsync(wizard);
        var run = await RestoreAsync(window);

        Assert.Single(restores).Result.SetResult(new RestoreLibraryAsNewResult(RestoreLibraryAsNewFailure.Other));
        await run;

        Assert.NotNull(wizard.Current);
        Assert.False(wizard.IsCompleted);
    });

    private SetupWizardHost OpenWizard()
    {
        var wizard = new SetupWizardHost(new ShellRegions(), new InMemorySettingsStore(), bed.Sender, bed.Localizer, bed.Session);
        wizard.Open(SetupWizardMode.FirstRun);
        return wizard;
    }

    private async Task<RestoreAsNewLibraryViewModel> OpenAsync(SetupWizardHost? wizard = null)
    {
        var sender = new HeldSender(this);
        var window = new RestoreAsNewLibraryViewModel(
            sender,
            bed.Session,
            new Locations(),
            new LibraryOpener(sender, bed.Platform, bed.Localizer),
            new LeaveLibraryGuard(sender, new UnsavedChangesGuard(bed.Localizer)),
            activity,
            bed.Notifications,
            files,
            bed.Platform,
            new FakeTextClipboard(),
            bed.Localizer,
            post: action => action(),
            setup: wizard);
        window.CloseRequested += (_, _) => closed = true;
        await window.InitializeAsync(Backup);
        return window;
    }

    private async Task<Task> RestoreAsync(RestoreAsNewLibraryViewModel window)
    {
        await TestWait.UntilAsync(() => window.RestoreCommand.CanExecute(null), () => $"Restore is off: {window.State}, {window.Fields.Error}");
        var run = window.RestoreCommand.ExecuteAsync(null);
        await TestWait.UntilAsync(() => !restores.IsEmpty, () => "the restore wasn't sent");
        return run;
    }

    private OpenLibraryResult Open(string directory)
    {
        opened.Enqueue(directory);
        return new OpenLibraryResult(directory, openError);
    }

    private sealed class Locations : ILibraryLocations
    {
        public string DefaultParentDirectory => @"D:\Libraries";

        public LibraryLocationInfo Inspect(string parentDirectory, string libraryName) => new(true, null, false, false);

        public bool IsAvailable(string libraryDirectory) => true;
    }

    private sealed class HeldSender(RestoreAsNewLibraryViewModelTests tests) : Testing.UseCases.FakeSender
    {
        public override Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is not RestoreLibraryAsNewCommand restore)
            {
                return tests.bed.Sender.Send(request, cancellationToken);
            }

            var result = new TaskCompletionSource<RestoreLibraryAsNewResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() => result.TrySetCanceled(cancellationToken));
            tests.restores.Enqueue((restore, result));
            return (Task<TResponse>)(object)result.Task;
        }
    }
}
