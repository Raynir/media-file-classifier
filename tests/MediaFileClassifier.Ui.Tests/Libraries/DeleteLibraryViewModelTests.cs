using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.Ui.Tests.Backups;
using MediaFileClassifier.Ui.ViewModels.Libraries;
using MediaFileClassifier.UseCases.Libraries.DeleteLibrary;
using MediaFileClassifier.UseCases.Libraries.GetLibraryBackupFiles;

namespace MediaFileClassifier.Ui.Tests.Libraries;

/// <summary>
/// Tests for the delete-library confirmation (E02-S07-T02): one click can't delete a library; the exact name must be
/// typed first.
/// </summary>
public sealed class DeleteLibraryViewModelTests
{
    private const string Family = @"D:\Family.mfc";

    [Fact]
    public async Task Load_ShowsTheItemCount_AndThatTheOpenLibraryIsClosedFirst()
    {
        var bed = new Bed(new LibraryDeletionInfo(Family, "Family", 12, IsOpen: true, Error: null));

        await bed.ViewModel.LoadAsync(Family, "Family");

        Assert.Equal("Delete the library “Family”?", bed.ViewModel.Heading);
        Assert.Equal("This deletes the library’s index of 12 items: its database, thumbnails, backups, custom covers and search pictures.", bed.ViewModel.Summary);
        Assert.Equal("Type Family to confirm.", bed.ViewModel.Prompt);
        Assert.True(bed.ViewModel.IsOpen);
        Assert.True(bed.ViewModel.CanConfirm);
    }

    [Fact]
    public async Task Delete_IsDisabled_UntilTheExactNameIsTyped()
    {
        var bed = new Bed(new LibraryDeletionInfo(Family, "Family", 3, IsOpen: false, Error: null));
        await bed.ViewModel.LoadAsync(Family, "Family");

        Assert.False(bed.ViewModel.DeleteCommand.CanExecute(null));
        bed.ViewModel.TypedName = "family";
        Assert.False(bed.ViewModel.DeleteCommand.CanExecute(null));
        bed.ViewModel.TypedName = "Famil";
        Assert.False(bed.ViewModel.DeleteCommand.CanExecute(null));
        bed.ViewModel.TypedName = "  Family ";
        Assert.True(bed.ViewModel.DeleteCommand.CanExecute(null));
    }

    [Fact]
    public async Task Delete_SendsTheCommand_AndCloses()
    {
        var bed = new Bed(new LibraryDeletionInfo(Family, "Family", 3, IsOpen: false, Error: null));
        await bed.ViewModel.LoadAsync(Family, "Family");
        var closed = false;
        bed.ViewModel.CloseRequested += (_, _) => closed = true;
        bed.ViewModel.TypedName = "Family";

        await bed.ViewModel.DeleteCommand.ExecuteAsync(null);

        Assert.Equal(Family, Assert.Single(bed.Deletes).LibraryDirectory);
        Assert.True(closed);
        Assert.True(bed.ViewModel.Result!.Deleted);
    }

    [Fact]
    public async Task Load_LibraryOpenElsewhere_ShowsWhy_AndCantBeDeleted()
    {
        var bed = new Bed(new LibraryDeletionInfo(Family, null, 0, IsOpen: false, LibraryOpenError.InUse));

        await bed.ViewModel.LoadAsync(Family, "Family");
        bed.ViewModel.TypedName = "Family";

        Assert.Equal("Family", bed.ViewModel.Name);
        Assert.Equal("This library is open in another window of the app.", bed.ViewModel.Error);
        Assert.False(bed.ViewModel.DeleteCommand.CanExecute(null));
    }

    [Fact]
    public async Task Delete_FailsAfterTheOpenLibraryWasClosed_SaysItWasClosed_AndStaysOpen()
    {
        var bed = new Bed(new LibraryDeletionInfo(Family, "Family", 3, IsOpen: true, Error: null))
        {
            DeleteResult = new DeleteLibraryResult(LibraryOpenError.NotWritable, FolderRemoved: false, KeptEntries: []),
        };
        await bed.ViewModel.LoadAsync(Family, "Family");
        var closed = false;
        bed.ViewModel.CloseRequested += (_, _) => closed = true;
        bed.ViewModel.TypedName = "Family";

        await bed.ViewModel.DeleteCommand.ExecuteAsync(null);

        Assert.False(closed);
        Assert.Null(bed.ViewModel.Result);
        Assert.StartsWith("The library was closed, but it couldn't be deleted.", bed.ViewModel.Error);
        Assert.False(bed.ViewModel.IsOpen);
    }

    [Fact]
    public async Task Delete_AfterAFailure_CanBeTriedAgain_OnceTheNameIsTypedAgain()
    {
        var bed = new Bed(new LibraryDeletionInfo(Family, "Family", 3, IsOpen: false, Error: null))
        {
            DeleteResult = new DeleteLibraryResult(LibraryOpenError.NotWritable, FolderRemoved: false, KeptEntries: []),
        };
        await bed.ViewModel.LoadAsync(Family, "Family");
        bed.ViewModel.TypedName = "Family";
        await bed.ViewModel.DeleteCommand.ExecuteAsync(null);
        Assert.False(bed.ViewModel.DeleteCommand.CanExecute(null));

        bed.ViewModel.TypedName = "Family ";

        Assert.Null(bed.ViewModel.Error);
        Assert.True(bed.ViewModel.DeleteCommand.CanExecute(null));
    }

    [Fact]
    public async Task Load_LibraryOpenElsewhere_DisablesTheNameBox()
    {
        var bed = new Bed(new LibraryDeletionInfo(Family, null, 0, IsOpen: false, LibraryOpenError.InUse));

        await bed.ViewModel.LoadAsync(Family, "Family");
        bed.ViewModel.TypedName = "Family";

        Assert.False(bed.ViewModel.CanConfirm);
        Assert.NotNull(bed.ViewModel.Error);
    }

    [Fact]
    public async Task Load_ADeleteCutShort_SaysDeletingFinishesIt()
    {
        var bed = new Bed(new LibraryDeletionInfo(Family, "Family", 0, IsOpen: false, Error: null) { IsPartial = true });

        await bed.ViewModel.LoadAsync(Family, "Family");

        Assert.StartsWith("An earlier delete of this library was cut short", bed.ViewModel.Summary);
    }

    [Theory]
    [InlineData(0, true, null)]
    [InlineData(1, true, @"1 backup in E:\Backups is kept.")]
    [InlineData(3, true, @"3 backups in E:\Backups are kept.")]
    [InlineData(3, false, null)]
    public async Task Load_SaysWhichBackupsAreKept(int count, bool hasFolder, string? expected)
    {
        var id = Id<Library>.New();
        var bed = new Bed(new LibraryDeletionInfo(Family, "Family", 2, IsOpen: false, Error: null) { LibraryId = id });
        if (hasFolder)
        {
            bed.Backups.Save(id, @"E:\Backups", includeThumbnails: false);
        }

        for (var index = 0; index < count; index++)
        {
            bed.BackupFiles.Add(new LibraryBackupFile($@"E:\Backups\{index}.mfcbackup", 1, null!));
        }

        await bed.ViewModel.LoadAsync(Family, "Family");
        await bed.ViewModel.KeptBackupsChecked;

        Assert.Equal(expected, bed.ViewModel.KeptBackups);
    }

    private sealed class Bed : FakeSender
    {
        private readonly LibraryDeletionInfo info;

        public Bed(LibraryDeletionInfo info)
        {
            this.info = info;
            ViewModel = new DeleteLibraryViewModel(this, TestLocalizer.EnUs(), Backups);
        }

        public LibraryBackupSettings Backups { get; } = new BackupBed().Settings;

        public List<LibraryBackupFile> BackupFiles { get; } = [];

        public DeleteLibraryViewModel ViewModel { get; }

        public DeleteLibraryResult DeleteResult { get; init; } = new(null, FolderRemoved: true, KeptEntries: []);

        public List<DeleteLibraryCommand> Deletes { get; } = [];

        protected override object? Handle(object request)
        {
            switch (request)
            {
                case GetLibraryDeletionInfoQuery:
                    return info;
                case GetLibraryBackupFilesQuery:
                    return new LibraryBackupFileList(FolderFound: true, BackupFiles);
                case DeleteLibraryCommand delete:
                    Deletes.Add(delete);
                    return DeleteResult;
                default:
                    return base.Handle(request);
            }
        }
    }
}
