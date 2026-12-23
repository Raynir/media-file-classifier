using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Ui.Editing;
using MediaFileClassifier.Ui.Import;
using MediaFileClassifier.Ui.Platform;
using MediaFileClassifier.Ui.ViewModels.Import;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.LibraryPackages.UndoImport;
using Microsoft.Extensions.DependencyInjection;
using Outcome = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.PackageMatchOutcome;

namespace MediaFileClassifier.Ui.Tests.Import;

public sealed class UndoImportViewModelTests : IAsyncLifetime
{
    private readonly Notifications notifications = new();
    private readonly Folders folders = new();
    private ImportReportTestBed bed = null!;
    private int closed;

    public async ValueTask InitializeAsync() => bed = await ImportReportTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public Task Initialize_WithNothingChanged_AsksWithoutTheDangerButton() => TestApp.RunAsync(async () =>
    {
        await bed.ReplaceAsync([ImportReportTestBed.Item(1, Outcome.Unmatched)]);

        var dialog = await OpenAsync();

        Assert.Equal(UndoDialogState.Confirm, dialog.State);
        Assert.True(dialog.IsClean);
        Assert.False(dialog.IsLossy);
        Assert.StartsWith("This puts your library back as it was before the import on ", dialog.Body, StringComparison.Ordinal);
    });

    [Fact]
    public Task Initialize_WithAnEditSince_SaysWhatWouldBeLost() => TestApp.RunAsync(async () =>
    {
        await bed.ReplaceAsync([ImportReportTestBed.Item(1, Outcome.Unmatched)]);
        await bed.AddItemsAsync(1, (_, item) => item.SetFavorite(true, ImportReportTestBed.T0.AddHours(1)));

        var dialog = await OpenAsync();

        Assert.True(dialog.IsLossy);
        Assert.Equal("1 edited item", dialog.Changes);
        Assert.Equal("Undo and lose 1 change", dialog.LoseText);
    });

    [Fact]
    public Task Initialize_WithoutAReport_Fails() => TestApp.RunAsync(async () =>
    {
        var dialog = await OpenAsync();

        Assert.Equal(UndoDialogState.Failed, dialog.State);
        Assert.Equal("This report was replaced or removed.", dialog.Failure);
    });

    [Fact]
    public Task Undo_Done_SaysSo_AndCloses() => TestApp.RunAsync(async () =>
    {
        await bed.ReplaceAsync([ImportReportTestBed.Item(1, Outcome.Unmatched)]);
        var dialog = await OpenAsync();

        await dialog.UndoCommand.ExecuteAsync(null);

        Assert.IsType<UndoPackageImportCommand>(Assert.Single(bed.Sender.Commands));
        Assert.Equal("Import undone. Your library is as it was.", Assert.Single(notifications.Sent).Message);
        Assert.Equal(1, closed);
    });

    [Theory]
    [InlineData(UndoImportOutcome.Unavailable, "The library isn't available.")]
    [InlineData(UndoImportOutcome.ImportRunning, "An import is running. Try again when it is done.")]
    [InlineData(UndoImportOutcome.Busy, "Another change to this import is still being applied. Try again in a moment.")]
    [InlineData(UndoImportOutcome.NoReport, "This report was replaced or removed.")]
    [InlineData(UndoImportOutcome.Expired, "The backup for this import was removed after 14 days or by a later import.")]
    [InlineData(UndoImportOutcome.BackupDamaged, "The backup is damaged, so nothing was changed.")]
    [InlineData(UndoImportOutcome.NotReplaced, "Couldn't put the backup in place. Your library wasn't changed.")]
    [InlineData(UndoImportOutcome.OpenFailed, "The restored library didn't open. The previous library was put back.")]
    public Task Undo_Refused_SaysWhy_AndStaysOpen(UndoImportOutcome outcome, string expected) => TestApp.RunAsync(async () =>
    {
        await bed.ReplaceAsync([ImportReportTestBed.Item(1, Outcome.Unmatched)]);
        var dialog = await OpenAsync();
        bed.Sender.Undo = () => new UndoPackageImportResult(outcome);

        await dialog.UndoCommand.ExecuteAsync(null);

        Assert.Equal(UndoDialogState.Failed, dialog.State);
        Assert.Equal(expected, dialog.Failure);
        Assert.False(dialog.ShowsOpenBackups);
        Assert.Empty(notifications.Sent);
        Assert.Equal(0, closed);
    });

    [Fact]
    public Task Undo_NotPutBack_NamesTheDatabase_AndOpensTheBackupsFolder() => TestApp.RunAsync(async () =>
    {
        await bed.ReplaceAsync([ImportReportTestBed.Item(1, Outcome.Unmatched)]);
        var dialog = await OpenAsync();
        var backups = bed.Library.Layout.BackupsDirectory;
        bed.Sender.Undo = () => new UndoPackageImportResult(UndoImportOutcome.NotPutBack, "old.db");

        await dialog.UndoCommand.ExecuteAsync(null);
        await dialog.OpenBackupsCommand.ExecuteAsync(null);

        Assert.Equal("Your library couldn't be put back. The previous database is in old.db.", dialog.Failure);
        Assert.True(dialog.ShowsOpenBackups);
        Assert.Equal(backups, Assert.Single(folders.Opened));
    });

    [Fact]
    public Task Undo_Throwing_SaysTheLibraryIsUnavailable() => TestApp.RunAsync(async () =>
    {
        await bed.ReplaceAsync([ImportReportTestBed.Item(1, Outcome.Unmatched)]);
        var dialog = await OpenAsync();
        bed.Sender.Undo = () => throw new IOException("boom");

        await dialog.UndoCommand.ExecuteAsync(null);

        Assert.Equal("The library isn't available.", dialog.Failure);
    });

    [Fact]
    public Task Dialog_WithStagedEdits_AsksFirst_AndStayOpensNothing() => TestApp.RunAsync(async () =>
    {
        var asked = 0;
        var guard = new UnsavedChangesGuard(TestLocalizer.EnUs())
        {
            Ask = _ =>
            {
                asked++;
                return Task.FromResult(UnsavedChangesChoice.Stay);
            },
        };
        using var registration = guard.Register(new StagedEditor());
        var made = 0;
        var dialog = new UndoImportDialog(
            () =>
            {
                made++;
                return null!;
            },
            TestLocalizer.EnUs(),
            guard);

        await dialog.ShowAsync();

        Assert.Equal((1, 0), (asked, made));
    });

    private async Task<UndoImportViewModel> OpenAsync()
    {
        var dialog = new UndoImportViewModel(bed.App.Services.GetRequiredService<ILibrarySession>(), bed.Sender, TestLocalizer.EnUs(), folders, notifications);
        dialog.CloseRequested += (_, _) => closed++;
        await dialog.InitializeAsync();
        return dialog;
    }

    private sealed class StagedEditor : IStagedEditor
    {
        public bool HasUnsavedChanges => true;

        public string Description => "A";

        public Task<bool> SaveAsync() => Task.FromResult(true);

        public void Discard()
        {
        }
    }

    private sealed class Notifications : INotificationService
    {
        public List<Notification> Sent { get; } = [];

        public void Notify(Notification notification) => Sent.Add(notification);
    }

    private sealed class Folders : IFolderLauncher
    {
        public List<string> Opened { get; } = [];

        public Task<bool> OpenFolderAsync(string path)
        {
            Opened.Add(path);
            return Task.FromResult(true);
        }
    }
}
