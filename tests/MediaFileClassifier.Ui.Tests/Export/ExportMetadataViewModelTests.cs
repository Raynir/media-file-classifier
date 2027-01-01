using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Export;
using MediaFileClassifier.Ui.ViewModels.Export;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ExportOptions;
using MediaFileClassifier.UseCases.LibraryPackages.ExportPackage;

namespace MediaFileClassifier.Ui.Tests.Export;

/// <summary>
/// Tests for the export dialog's view model (E07-S08-T02, D924 to D928): the options reach the export command, the
/// estimate follows them, and the dialog follows the one export job through its states.
/// </summary>
public sealed class ExportMetadataViewModelTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Open_ShowsTheLibraryPackageOfTheWholeLibrary_WithTheActiveModelsEmbeddings()
    {
        var bed = new ExportBed(rows: [new EmbeddingModelRows(ExportBed.Clip.Id, 1000, 512)]);

        var dialog = await bed.OpenAsync();

        Assert.True(dialog.IsOptions);
        Assert.True(dialog.IsPackage);
        Assert.True(dialog.IsScopeLibrary);
        Assert.True(dialog.IsEmbeddingsActive);
        Assert.Equal("42 items", dialog.LibraryDetail);
        Assert.False(dialog.HasSelection);
        Assert.False(dialog.ShowAllModels);
        Assert.True(dialog.ShowCollections);
        Assert.Equal("Photos-metadata-2026-12-20.mfcpkg", dialog.SuggestedName);
        Assert.True(dialog.CanExport);
    }

    [Fact]
    public async Task Estimate_AddsTheScopesItemsAndTheChosenEmbeddings()
    {
        var other = new ExportModelInfo(ExportBed.Siglip.Id, "SigLIP", 400, 768, false);
        var library = ExportBed.Library(models: [new ExportModelInfo(ExportBed.Clip.Id, "CLIP ViT-B/32", 1000, 512, true), other]);
        var bed = new ExportBed(library, [new EmbeddingModelRows(ExportBed.Clip.Id, 1000, 512), new EmbeddingModelRows(ExportBed.Siglip.Id, 400, 768)]);
        var dialog = await bed.OpenAsync();
        var items = ExportSizeEstimate.PackageBaseBytes + (42 * ExportSizeEstimate.PackageBytesPerItem);
        var clip = 1000 * ((512 * 2L) + 12);
        var siglip = 400 * ((768 * 2L) + 12);

        Assert.True(dialog.ShowAllModels);
        Assert.Equal(clip, dialog.ActiveBytes);
        Assert.Equal(clip + siglip, dialog.AllBytes);
        Assert.Equal(items + clip, dialog.EstimatedBytes);

        dialog.IsEmbeddingsAll = true;
        Assert.Equal(items + clip + siglip, dialog.EstimatedBytes);

        dialog.IsEmbeddingsNone = true;
        Assert.Equal(items, dialog.EstimatedBytes);
        Assert.Contains("Package size: about", dialog.SizeText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Estimate_ForAFlatFile_IgnoresEmbeddings_AndSaysFileSize()
    {
        var bed = new ExportBed(rows: [new EmbeddingModelRows(ExportBed.Clip.Id, 1000, 512)]);
        var dialog = await bed.OpenAsync();

        dialog.IsCsv = true;

        Assert.Equal(42 * ExportSizeEstimate.FlatBytesPerItem, dialog.EstimatedBytes);
        Assert.StartsWith("File size: about", dialog.SizeText, StringComparison.Ordinal);
        Assert.False(dialog.ShowInclude);
        Assert.True(dialog.IsFlat);
    }

    [Fact]
    public async Task Open_WithNoEmbeddings_ReplacesTheChoicesWithAnExplanation()
    {
        var bed = new ExportBed(ExportBed.Library(models: []));

        var dialog = await bed.OpenAsync();

        Assert.False(dialog.ShowEmbeddingChoices);
        Assert.True(dialog.ShowNoEmbeddings);
    }

    [Fact]
    public async Task Open_WithNoCollectionsOrSearches_HidesTheCollectionsRow()
    {
        var bed = new ExportBed(ExportBed.Library(collections: 0, searches: 0));

        Assert.False((await bed.OpenAsync()).ShowCollections);
    }

    [Theory]
    [InlineData(PackageEmbeddings.None)]
    [InlineData(PackageEmbeddings.ActiveModel)]
    [InlineData(PackageEmbeddings.AllModels)]
    public async Task Export_SendsTheChosenEmbeddingsAndTheChosenFile(PackageEmbeddings embeddings)
    {
        var bed = new ExportBed();
        var dialog = await bed.OpenAsync();
        dialog.Embeddings = embeddings;

        await dialog.ExportCommand.ExecuteAsync(null);

        var command = Assert.Single(bed.Sender.Started);
        Assert.Equal(new LibraryPackageOptions(PackageScope.Library, embeddings), command.Options);
        Assert.Equal(@"D:\Backups\Photos.mfcpkg", command.DestinationPath);
        Assert.Equal(ExportFormat.Package, command.Format);
        Assert.True(dialog.IsRunning);
    }

    [Theory]
    [InlineData(ExportFormat.Csv, "csv", "*.csv", ".csv")]
    [InlineData(ExportFormat.Json, "json", "*.json", ".json")]
    [InlineData(ExportFormat.Package, "package", "*.mfcpkg", ".mfcpkg")]
    public async Task Export_AsAFlatFile_SendsTheFormat_WithoutEmbeddings_AndRemembersIt(ExportFormat format, string remembered, string pattern, string extension)
    {
        var bed = new ExportBed();
        var dialog = await bed.OpenAsync();
        dialog.FileFormat = format;
        dialog.Embeddings = PackageEmbeddings.AllModels;

        await dialog.ExportCommand.ExecuteAsync(null);

        var command = Assert.Single(bed.Sender.Started);
        Assert.Equal(format, command.Format);
        Assert.Equal(format == ExportFormat.Package ? PackageEmbeddings.AllModels : PackageEmbeddings.None, command.Options.Embeddings);
        var request = Assert.Single(bed.Dialogs.SaveRequests);
        Assert.EndsWith(extension, request.SuggestedName, StringComparison.Ordinal);
        Assert.Equal([pattern], Assert.Single(request.FileTypes).Patterns);
        Assert.Equal(remembered, bed.Settings.Get(MetadataExportSettings.LastFormat));
        Assert.Equal(format, (await bed.OpenAsync()).FileFormat);
    }

    [Fact]
    public async Task Open_FromAFolder_TicksThatFolder_AndExportsOnlyIt()
    {
        var bed = new ExportBed();
        var trips = ExportBed.Folders[0];
        var dialog = await bed.OpenAsync(new ExportPreset(PackageScope.Folders, [trips.Id]));

        Assert.True(dialog.IsScopeFolders);
        Assert.Equal([true, false], dialog.Folders.Select(folder => folder.IsChosen));
        Assert.Equal(30, dialog.ScopeItemCount);
        Assert.Equal("1 folder · 30 items", dialog.FoldersDetail);
        Assert.Null(dialog.OfflineNote);
        Assert.Equal(PackageScope.Folders, bed.Sender.RowQueries[^1].Scope);

        await dialog.ExportCommand.ExecuteAsync(null);

        var options = Assert.Single(bed.Sender.Started).Options;
        Assert.Equal(PackageScope.Folders, options.Scope);
        Assert.Equal([trips.Id], options.FolderIds);
    }

    [Fact]
    public async Task Folders_TickingAnOfflineFolder_CountsItsItemsAndSaysTheyAreOffline()
    {
        var bed = new ExportBed();
        var dialog = await bed.OpenAsync(new ExportPreset(PackageScope.Folders, [ExportBed.Folders[0].Id]));

        dialog.Folders[1].IsChosen = true;

        Assert.Equal(42, dialog.ScopeItemCount);
        Assert.Equal("12 of these files are offline. Their metadata is still exported.", dialog.OfflineNote);
        Assert.Equal("2 folders · 42 items", dialog.FoldersDetail);
    }

    [Fact]
    public async Task Folders_WithNoneTicked_DisablesExport_AndSaysToPickOne()
    {
        var bed = new ExportBed();
        var dialog = await bed.OpenAsync(new ExportPreset(PackageScope.Folders, [ExportBed.Folders[0].Id]));

        dialog.ClearFoldersCommand.Execute(null);

        Assert.False(dialog.CanExport);
        Assert.Equal("Pick at least one folder", dialog.WhyCannotExport);
        Assert.Empty(dialog.FoldersDetail);
        await dialog.ExportCommand.ExecuteAsync(null);
        Assert.Empty(bed.Sender.Started);
        Assert.Empty(bed.Dialogs.SaveRequests);

        dialog.SelectAllFoldersCommand.Execute(null);
        Assert.True(dialog.CanExport);
        Assert.Equal(42, dialog.ScopeItemCount);
    }

    [Fact]
    public async Task Open_WithASelection_OffersItAndExportsExactlyThoseItems()
    {
        var bed = new ExportBed();
        var items = new List<Id<MediaItem>> { Id<MediaItem>.New(), Id<MediaItem>.New(), Id<MediaItem>.New() };
        var dialog = await bed.OpenAsync(new ExportPreset(PackageScope.Selection, null, items));

        Assert.True(dialog.HasSelection);
        Assert.True(dialog.IsScopeSelection);
        Assert.Equal("3 items", dialog.SelectionDetail);
        Assert.Equal(3, dialog.ScopeItemCount);

        await dialog.ExportCommand.ExecuteAsync(null);

        var options = Assert.Single(bed.Sender.Started).Options;
        Assert.Equal(PackageScope.Selection, options.Scope);
        Assert.Equal(items, options.ItemIds);
    }

    [Fact]
    public async Task Open_WithASelectionButTheLibraryScope_OffersTheSelectionRow()
    {
        var bed = new ExportBed();

        var dialog = await bed.OpenAsync(new ExportPreset(PackageScope.Library, null, [Id<MediaItem>.New()]));

        Assert.True(dialog.IsScopeLibrary);
        Assert.True(dialog.HasSelection);
        Assert.Equal("1 item", dialog.SelectionDetail);
    }

    [Theory]
    [InlineData(PackageScope.Selection)]
    [InlineData(PackageScope.Folders)]
    public async Task Open_ForAScopeWithNothingToExport_FallsBackToTheWholeLibrary(PackageScope scope)
    {
        var bed = new ExportBed();

        Assert.True((await bed.OpenAsync(new ExportPreset(scope))).IsScopeLibrary);
    }

    [Fact]
    public async Task Open_ForAnEmptyLibrary_DisablesExport()
    {
        var bed = new ExportBed(ExportBed.Library(folders: []));

        var dialog = await bed.OpenAsync();

        Assert.False(dialog.CanExport);
        Assert.Equal("There are no items to export.", dialog.WhyCannotExport);
    }

    [Fact]
    public async Task Export_WhenTheSaveDialogIsCancelled_ReturnsToTheOptionsUnchanged()
    {
        var bed = new ExportBed();
        bed.Dialogs.SavePath = null;
        var dialog = await bed.OpenAsync();
        dialog.IsEmbeddingsNone = true;

        await dialog.ExportCommand.ExecuteAsync(null);

        Assert.Single(bed.Dialogs.SaveRequests);
        Assert.Empty(bed.Sender.Started);
        Assert.True(dialog.IsOptions);
        Assert.True(dialog.IsEmbeddingsNone);
        Assert.Null(dialog.StartProblem);
    }

    [Fact]
    public async Task Export_WhenTheSaveDialogFails_ShowsAProblemAndStaysOnTheOptions()
    {
        var bed = new ExportBed();
        bed.Dialogs.Error = new InvalidOperationException("The chosen file has no local path.");
        var dialog = await bed.OpenAsync();

        await dialog.ExportCommand.ExecuteAsync(null);

        Assert.Empty(bed.Sender.Started);
        Assert.True(dialog.IsOptions);
        Assert.NotNull(dialog.StartProblem);
    }

    [Fact]
    public async Task Open_WithTooLittleRoom_DisablesExportAndSaysHowMuchIsNeeded()
    {
        var bed = new ExportBed();
        bed.Space.Free = 1000;

        var dialog = await bed.OpenAsync();

        Assert.True(dialog.NoSpace);
        Assert.False(dialog.CanExport);
        Assert.StartsWith("Not enough free space on D:", dialog.NoSpaceText, StringComparison.Ordinal);
        Assert.Null(dialog.FreeText);
    }

    [Fact]
    public async Task Export_ToAFullDrive_DoesNotStart_AndTellsWhichDrive()
    {
        var bed = new ExportBed();
        bed.Space.ByPath[@"D:\Backups\Photos.mfcpkg"] = 1000;
        var dialog = await bed.OpenAsync();
        Assert.True(dialog.CanExport);

        await dialog.ExportCommand.ExecuteAsync(null);

        Assert.Empty(bed.Sender.Started);
        Assert.True(dialog.IsOptions);
        Assert.StartsWith("Not enough free space on E:", dialog.StartProblem, StringComparison.Ordinal);

        // The button stays usable, so the user can pick another place.
        Assert.True(dialog.CanExport);
    }

    [Theory]
    [InlineData(ExportPackageOutcome.Busy, "An export is already running.")]
    [InlineData(ExportPackageOutcome.DestinationFolderMissing, "The destination isn't available any more.")]
    [InlineData(ExportPackageOutcome.Unavailable, "Open a library first.")]
    public async Task Export_WhenTheCommandRefuses_StaysOnTheOptionsWithTheReason(ExportPackageOutcome outcome, string reason)
    {
        var bed = new ExportBed();
        bed.Sender.Outcome = outcome;
        var dialog = await bed.OpenAsync();

        await dialog.ExportCommand.ExecuteAsync(null);

        Assert.True(dialog.IsOptions);
        Assert.Equal(reason, dialog.StartProblem);
    }

    [Fact]
    public async Task Running_ShowsTheStageAndProgress_ThenFinishesWithWhatTheFileHolds()
    {
        var bed = new ExportBed();
        var dialog = await bed.OpenAsync();
        await dialog.ExportCommand.ExecuteAsync(null);
        Assert.Equal("Preparing…", dialog.StageText);
        Assert.True(dialog.IsIndeterminate);
        Assert.Equal("Exporting 42 items to", dialog.RunningTitle);

        bed.Exports.Report(new LibraryPackageProgress(21, 42));

        Assert.Equal("Writing items", dialog.StageText);
        Assert.False(dialog.IsIndeterminate);
        Assert.Equal(50, dialog.Percent);
        Assert.Equal("50%", dialog.PercentText);
        Assert.Equal("21 of 42", dialog.CountText);

        bed.Exports.Report(new LibraryPackageProgress(42, 42));
        Assert.Equal("Finishing the file…", dialog.StageText);

        bed.Finish(ProcessingJobState.Completed, ExportBed.Result(42, 1_500_000, ExportBed.Clip.Id));

        Assert.True(dialog.IsDone);
        Assert.Equal($"42 items · {MediaFileClassifier.Ui.Localization.Format.FileSize(1_500_000)}", dialog.DoneSummary);
        Assert.Equal("Included: embeddings of CLIP ViT-B/32 · 2 collections · 1 saved search", dialog.DoneIncluded);
        Assert.Equal(@"D:\Backups\Photos.mfcpkg", dialog.DestinationPath);
    }

    [Fact]
    public async Task Done_WithoutEmbeddings_SaysSo_AndAFlatFileSaysNothingAboutWhatItHolds()
    {
        var bed = new ExportBed();
        var dialog = await bed.OpenAsync();
        await dialog.ExportCommand.ExecuteAsync(null);
        bed.Finish(ProcessingJobState.Completed, ExportBed.Result());
        Assert.Equal("Embeddings: not included.", dialog.DoneIncluded);

        dialog.CloseCommand.Execute(null);
        dialog.WindowClosed();
        var flat = await bed.OpenAsync();
        flat.IsCsv = true;
        await flat.ExportCommand.ExecuteAsync(null);
        bed.Finish(ProcessingJobState.Completed, ExportBed.Result());

        Assert.True(flat.IsDone);
        Assert.Null(flat.DoneIncluded);
    }

    [Fact]
    public async Task Failed_ShowsTheReason_AndTryAgainRepeatsTheSameExport()
    {
        var bed = new ExportBed();
        var dialog = await bed.OpenAsync();
        await dialog.ExportCommand.ExecuteAsync(null);

        bed.Finish(ProcessingJobState.Failed, error: "There is not enough space on the disk.");

        Assert.True(dialog.IsFailed);
        Assert.Equal("The destination drive is full.", dialog.FailureText);
        Assert.True(dialog.CanChooseOtherPlace);

        await dialog.TryAgainCommand.ExecuteAsync(null);

        Assert.Equal(2, bed.Sender.Started.Count);
        Assert.Equal(bed.Sender.Started[0], bed.Sender.Started[1]);
        Assert.True(dialog.IsRunning);
    }

    [Fact]
    public async Task Failed_ForAnUnknownReason_SaysSomethingWentWrong_WithoutOfferingAnotherPlace()
    {
        var bed = new ExportBed();
        var dialog = await bed.OpenAsync();
        await dialog.ExportCommand.ExecuteAsync(null);

        bed.Finish(ProcessingJobState.Failed, error: "The export failed: boom");

        Assert.Equal("Something went wrong while writing the file. Details are in the log.", dialog.FailureText);
        Assert.False(dialog.CanChooseOtherPlace);
        await dialog.CopyDetailsCommand.ExecuteAsync(null);
        Assert.Contains("boom", bed.Clipboard.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Failed_ChooseAnotherPlace_AsksForANewFile_AndExportsThere()
    {
        var bed = new ExportBed();
        var dialog = await bed.OpenAsync();
        await dialog.ExportCommand.ExecuteAsync(null);
        bed.Finish(ProcessingJobState.Failed, error: "Access to the path is denied.");
        bed.Dialogs.SavePath = @"E:\Other\Photos.mfcpkg";

        await dialog.ChooseAnotherPlaceCommand.ExecuteAsync(null);

        Assert.Equal(2, bed.Dialogs.SaveRequests.Count);
        Assert.Equal(@"E:\Other\Photos.mfcpkg", bed.Sender.Started[^1].DestinationPath);
        Assert.True(dialog.IsRunning);
    }

    [Fact]
    public async Task CancelExport_AsksTheJobToStop_AndTheDialogShowsCancelled()
    {
        var bed = new ExportBed();
        var dialog = await bed.OpenAsync();
        await dialog.ExportCommand.ExecuteAsync(null);

        await dialog.CancelExportCommand.ExecuteAsync(null);
        Assert.Equal([bed.Sender.JobId], bed.JobSystem.Cancelled);
        Assert.True(dialog.IsRunning);

        // Progress stays set after a cancel (PackageExports): the job's end decides.
        bed.Exports.Report(new LibraryPackageProgress(5, 42));
        bed.Jobs.Finish(new JobFinishedEventArgs(new JobProgress(bed.Sender.JobId, PackageExportJobs.Job, "Export metadata", [], null), ProcessingJobState.Cancelled));

        Assert.True(dialog.IsCancelled);
        Assert.False(dialog.IsRunning);
    }

    [Fact]
    public async Task Close_WhileRunning_LeavesTheExportRunning_AndTheNextDialogFollowsIt()
    {
        var bed = new ExportBed();
        var dialog = await bed.OpenAsync();
        await dialog.ExportCommand.ExecuteAsync(null);

        dialog.WindowClosed();
        var again = await bed.OpenAsync();

        Assert.Empty(bed.JobSystem.Cancelled);
        Assert.Equal(ExportRunState.Running, bed.Runner.State);
        Assert.True(again.IsRunning);
        Assert.Equal(@"D:\Backups\Photos.mfcpkg", again.DestinationPath);
    }

    [Fact]
    public async Task Close_AfterItEnded_ForgetsTheResult_SoTheNextDialogShowsTheOptions()
    {
        var bed = new ExportBed();
        var dialog = await bed.OpenAsync();
        await dialog.ExportCommand.ExecuteAsync(null);
        bed.Finish(ProcessingJobState.Completed, ExportBed.Result());

        dialog.WindowClosed();

        Assert.Equal(ExportRunState.Idle, bed.Runner.State);
        Assert.True((await bed.OpenAsync()).IsOptions);
        Assert.True(Assert.Single(bed.Notifications.Sent).IsSeen);
    }

    [Fact]
    public async Task CopyPath_PutsThePathOnTheClipboard_AndSaysCopiedForThreeSeconds()
    {
        var bed = new ExportBed();
        var dialog = await bed.OpenAsync();
        await dialog.ExportCommand.ExecuteAsync(null);
        bed.Finish(ProcessingJobState.Completed, ExportBed.Result());

        var copying = dialog.CopyPathCommand.ExecuteAsync(null);

        Assert.Equal(@"D:\Backups\Photos.mfcpkg", bed.Clipboard.Text);
        Assert.True(dialog.PathCopied);
        bed.Clock.Advance(TimeSpan.FromSeconds(3));
        await copying.WaitAsync(Token);
        Assert.False(dialog.PathCopied);
    }

    [Fact]
    public async Task ShowInFolder_RevealsTheExportedFile()
    {
        var bed = new ExportBed();
        var platform = new RecordingPlatform();
        var runner = new MetadataExportRunner(bed.Sender, bed.Exports, bed.Notifications, MediaFileClassifier.Ui.Localization.Localizer.Current, platform, bed.Jobs, bed.JobSystem, bed.Clock, post: action => action());
        var dialog = new ExportMetadataViewModel(bed.Sender, runner, bed.Dialogs, bed.Space, bed.Clipboard, bed.Settings, MediaFileClassifier.Ui.Localization.Localizer.Current, bed.Clock);
        await dialog.InitializeAsync(new ExportPreset(), Token);
        await dialog.ExportCommand.ExecuteAsync(null);

        await dialog.ShowInFolderCommand.ExecuteAsync(null);

        var revealed = Assert.Single(platform.Revealed);
        Assert.Equal(@"D:\Backups", revealed.Folder.Id);
        Assert.Equal("Photos.mfcpkg", revealed.RelativePath);
    }
}
