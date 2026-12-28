using System.Diagnostics;
using System.Security.Cryptography;
using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Sidecars;
using MediaFileClassifier.Infrastructure.Media.Sidecars;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Sizing;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Libraries;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Sidecars;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Sidecars;

/// <summary>
/// The background sidecar writes against a real library and real files (E07-S10-T03).
/// </summary>
public sealed class SidecarSynchronizerTests
{
    private const int BatchSize = 10;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Edit_WhileOff_WritesNothing()
    {
        await using var bed = await SidecarTestBed.CreateAsync(enabled: false);
        var item = await bed.AddAsync("a.jpg");

        await bed.EditAndWriteAsync(item, new MetadataEdit.AddTag("cat"));

        Assert.False(bed.HasSidecar("a.jpg"));
        Assert.Null(bed.State.Position);
    }

    [Fact]
    public async Task Edits_SetReplaceAndClear_ReachTheSidecar()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var item = await bed.AddAsync("trip/a.jpg");

        await bed.EditAndWriteAsync(item, new MetadataEdit.AddTag("cat"), new MetadataEdit.AddTag("dog"), Title("Pets"));
        Assert.Equal(["cat", "dog"], bed.TagsOf("trip/a.jpg"));
        Assert.Equal("Pets", bed.TitleOf("trip/a.jpg"));

        await bed.EditAndWriteAsync(item, new MetadataEdit.RemoveTag(TagName.From("cat")), new MetadataEdit.RevertField(DescriptiveField.Title));
        Assert.Equal(["dog"], bed.TagsOf("trip/a.jpg"));
        Assert.Null(bed.TitleOf("trip/a.jpg"));
    }

    [Fact]
    public async Task Edit_KeepsKeywordsOfOtherTools()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var item = await bed.AddAsync("a.jpg");
        await bed.EditAndWriteAsync(item, new MetadataEdit.AddTag("cat"));
        var sidecar = bed.PathOf("a.jpg") + ".xmp";
        var text = await File.ReadAllTextAsync(sidecar, Token);
        await File.WriteAllTextAsync(sidecar, text.Replace("<rdf:li>cat</rdf:li>", "<rdf:li>cat</rdf:li><rdf:li>theirs</rdf:li>", StringComparison.Ordinal), Token);

        await bed.EditAndWriteAsync(item, new MetadataEdit.RemoveTag(TagName.From("cat")), new MetadataEdit.AddTag("dog"));

        Assert.Equal(["dog", "theirs"], bed.TagsOf("a.jpg"));
    }

    [Fact]
    public async Task TurningOn_WritesTheExistingItems_AndOnlyThoseWithValues()
    {
        await using var bed = await SidecarTestBed.CreateAsync(enabled: false);
        var items = await bed.AddAsync(["a.jpg", "b.jpg", "empty.jpg"]);
        await bed.EditAsync([items[0], items[1]], new MetadataEdit.AddTag("cat"));

        await bed.SetEnabledAsync(true);

        Assert.Equal(["cat"], bed.TagsOf("a.jpg"));
        Assert.Equal(["cat"], bed.TagsOf("b.jpg"));
        Assert.False(bed.HasSidecar("empty.jpg"));
        Assert.False(bed.State.WritesAll);
    }

    [Fact]
    public async Task TurningOffAndOnAgain_LeavesTheFiles_ThenWritesAllAgain()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var item = await bed.AddAsync("a.jpg");
        await bed.EditAndWriteAsync(item, new MetadataEdit.AddTag("cat"));

        await bed.SetEnabledAsync(false);
        await bed.EditAndWriteAsync(item, new MetadataEdit.AddTag("dog"));
        Assert.Equal(["cat"], bed.TagsOf("a.jpg"));

        await bed.SetEnabledAsync(true);
        Assert.Equal(["cat", "dog"], bed.TagsOf("a.jpg"));
    }

    [Theory]
    [InlineData(true, SidecarMode.Off, false)]
    [InlineData(false, SidecarMode.On, true)]
    [InlineData(true, SidecarMode.SameAsLibrary, true)]
    public async Task FolderMode_WinsOverTheLibrary(bool library, SidecarMode mode, bool expected)
    {
        await using var bed = await SidecarTestBed.CreateAsync(library);
        Assert.True(await bed.SetModeAsync(mode));
        var item = await bed.AddAsync("a.jpg");

        await bed.EditAndWriteAsync(item, new MetadataEdit.AddTag("cat"));

        Assert.Equal(expected, bed.HasSidecar("a.jpg"));
    }

    [Fact]
    public async Task Pair_BothFilesGetTheShownValues()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var items = await bed.AddAsync(["a.jpg", "a.cr2"]);
        await bed.PairAsync(items[1], items[0]);

        await bed.EditAndWriteAsync(items[0], new MetadataEdit.AddTag("cat"), new MetadataEdit.AddTag("dog"));
        await bed.EditAndWriteAsync(items[0], new MetadataEdit.RemoveTag(TagName.From("cat")));

        Assert.Equal(["dog"], bed.TagsOf("a.jpg"));
        Assert.Equal(["dog"], bed.TagsOf("a.cr2"));
    }

    [Fact]
    public async Task FirstAnalysis_LaterAnalyzersWithoutAHistoryLine_AreWritten()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var item = await bed.AddAsync("a.jpg");
        var job = Id<ProcessingJob>.New();

        await bed.AnalyzeAsync(item, "cat", job);
        await bed.Synchronizer.IdleAsync();
        await bed.AnalyzeAsync(item, "sofa", job, AnalyzerKeys.Ocr);
        await bed.Synchronizer.IdleAsync();

        Assert.Equal(["cat", "sofa"], bed.TagsOf("a.jpg"));
    }

    [Fact]
    public async Task FirstAnalysis_StillRunningWhenTheAppCloses_IsLookedAtAgain()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var item = await bed.AddAsync("a.jpg");
        var job = new ProcessingJob { Id = Id<ProcessingJob>.New(), Type = "analysis", Description = "Analyze", State = ProcessingJobState.Running, CreatedAt = DataAccess.LibraryTestBed.Start };
        await bed.Library.Jobs.AddJobAsync(job, [], Token);
        await bed.AnalyzeAsync(item, "cat", job.Id);
        await bed.Synchronizer.IdleAsync();
        Assert.Equal(["cat"], bed.TagsOf("a.jpg"));

        // Stored right before the app quits: nobody hears of it, and the history has no line for it.
        await bed.CloseAsync();
        await bed.AnalyzeAsync(item, "sofa", job.Id, AnalyzerKeys.Ocr, notifies: false);
        await bed.RestartAsync();

        Assert.Equal(["cat", "sofa"], bed.TagsOf("a.jpg"));
    }

    [Fact]
    public async Task ClosedBeforeWriting_GoesOnAfterTheRestart_AlsoWithRemovedTags()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var item = await bed.AddAsync("a.jpg");
        await bed.EditAndWriteAsync(item, new MetadataEdit.AddTag("cat"), new MetadataEdit.AddTag("dog"));

        bed.Writer.Before = _ => new TaskCompletionSource<SidecarWriteResult?>().Task;
        var before = bed.Writer.Writes;
        await bed.EditAsync([item], new MetadataEdit.RemoveTag(TagName.From("cat")));
        await TestWait.UntilAsync(() => bed.Writer.Writes > before, () => "no write started");
        await bed.CloseAsync();
        Assert.Equal(["cat", "dog"], bed.TagsOf("a.jpg"));

        bed.Writer.Before = null;
        await bed.RestartAsync();

        Assert.Equal(["dog"], bed.TagsOf("a.jpg"));
    }

    [Fact]
    public async Task ClosedWhileWritingAllItems_WritesTheRestAfterTheRestart()
    {
        await using var bed = await SidecarTestBed.CreateAsync(enabled: false);
        var items = await bed.AddAsync(["a.jpg", "b.jpg", "c.jpg"]);
        await bed.EditAsync(items, new MetadataEdit.AddTag("cat"));
        bed.Writer.Before = _ => bed.Writer.Writes > 1 ? new TaskCompletionSource<SidecarWriteResult?>().Task : Task.FromResult<SidecarWriteResult?>(null);
        await bed.Library.UpdateSettingsAsync(settings => settings with { SidecarsEnabled = true }, Token);
        bed.Synchronizer.Request();
        await TestWait.UntilAsync(() => bed.Writer.Writes > 1, () => "the second write didn't start");
        await bed.CloseAsync();
        Assert.Equal(1, items.Count(item => bed.HasSidecar(item.Path.Value)));

        bed.Writer.Before = null;
        await bed.RestartAsync();

        Assert.All(items, item => Assert.True(bed.HasSidecar(item.Path.Value)));
    }

    [Fact]
    public async Task DriveGoneDuringTheRun_KeepsTheChanges_UntilItIsBack()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var item = await bed.AddAsync("a.jpg");
        await bed.EditAndWriteAsync(item, new MetadataEdit.AddTag("cat"), new MetadataEdit.AddTag("dog"));
        var position = bed.State.Position;
        var away = bed.Root + "-away";
        bed.Writer.Before = _ =>
        {
            Directory.Move(bed.Root, away);
            return Task.FromResult<SidecarWriteResult?>(null);
        };

        await bed.EditAndWriteAsync(item, new MetadataEdit.RemoveTag(TagName.From("cat")));
        Assert.Equal(position, bed.State.Position);
        Assert.DoesNotContain(bed.Reports.SelectMany(report => report.Folders), folder => folder.HasProblems);

        bed.Writer.Before = null;
        Directory.Move(away, bed.Root);
        bed.Synchronizer.Request();
        await bed.Synchronizer.IdleAsync();

        Assert.Equal(["dog"], bed.TagsOf("a.jpg"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HistoryClearedOrPrunedMeanwhile_StillWritesTheCurrentValues(bool clears)
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        bed.LibraryBed.PrunesHistory = true;
        var item = await bed.AddAsync("a.jpg");
        await bed.EditAndWriteAsync(item, new MetadataEdit.AddTag("cat"));

        await bed.CloseAsync();
        await bed.EditWhileClosedAsync(item, new MetadataEdit.AddTag("dog"));
        await bed.RestartAsync(() => ForgetHistoryAsync(bed, clears));

        Assert.Equal(["cat", "dog"], bed.TagsOf("a.jpg"));
        Assert.False(bed.State.WritesAll);
    }

    [Fact]
    public async Task HistoryClearedWhileASidecarIsWritten_LosesNoChangeMadeMeanwhile()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        bed.LibraryBed.PrunesHistory = true;
        var items = await bed.AddAsync(["a.jpg", "b.jpg"]);
        var held = new TaskCompletionSource<SidecarWriteResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        bed.Writer.Before = _ => held.Task;
        await bed.EditAsync(items, new MetadataEdit.AddTag("cat"));
        await TestWait.UntilAsync(() => bed.Writer.Writes > 0, () => "no write started");

        await bed.EditAsync(items, new MetadataEdit.AddTag("dog"));
        await ForgetHistoryAsync(bed, clears: true);
        held.SetResult(null);
        await bed.Synchronizer.IdleAsync();

        Assert.All(items, item => Assert.Equal(["cat", "dog"], bed.TagsOf(item.Path.Value)));
    }

    [Fact]
    public async Task HistoryMarkedForPruning_IsStillRead_AndDeletingItLaterWritesNothingAgain()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        bed.LibraryBed.PrunesHistory = true;
        var items = await bed.AddAsync(["a.jpg", "b.jpg"]);
        await bed.EditAsync(items, new MetadataEdit.AddTag("cat"), new MetadataEdit.AddTag("dog"));
        await bed.Synchronizer.IdleAsync();

        // The app stopped after pruning marked the operations and before it deleted their rows.
        await bed.CloseAsync();
        await bed.EditWhileClosedAsync(items[0], new MetadataEdit.RemoveTag(TagName.From("cat")));
        await bed.RestartAsync(() => ExecuteAsync(
            bed, """UPDATE "metadata_log_operation" SET "is_pruned" = 1, "operation_id" = lower(hex(randomblob(16))), "undoes" = NULL"""));
        Assert.Equal(["dog"], bed.TagsOf("a.jpg"));

        await ForgetHistoryAsync(bed, clears: false);
        var before = bed.Writer.Writes;
        await bed.EditAndWriteAsync(items[1], new MetadataEdit.AddTag("sofa"));

        Assert.Equal(["cat", "dog", "sofa"], bed.TagsOf("b.jpg"));
        Assert.DoesNotContain(bed.Writer.Paths.Skip(before), path => path.EndsWith("a.jpg", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RemovedItem_WhoseHistoryIsDeleted_HasTheOthersCheckedOnce()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var items = await bed.AddAsync(["a.jpg", "b.jpg"]);
        await bed.EditAsync(items, new MetadataEdit.AddTag("cat"));
        await bed.Synchronizer.IdleAsync();

        await bed.CloseAsync();
        await bed.EditWhileClosedAsync(items[0], new MetadataEdit.AddTag("dog"));
        await bed.EditWhileClosedAsync(items[1], new MetadataEdit.RemoveTag(TagName.From("cat")), new MetadataEdit.AddTag("sofa"));
        await bed.RestartAsync(() => ExecuteAsync(
            bed, $"""UPDATE "media_item" SET "status" = {(int)MediaItemStatus.Excluded} WHERE "id" = '{items[0].Id}'; DELETE FROM "metadata_log_change" WHERE "item_id" = '{items[0].Id}'"""));

        Assert.Equal(["sofa"], bed.TagsOf("b.jpg"));
        Assert.Equal(["cat"], bed.TagsOf("a.jpg"));
        Assert.False(bed.State.WritesAll);
    }

    [Fact]
    public async Task Restore_AndItsUndo_UpdateTheSidecar()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var item = await bed.AddAsync("a.jpg");
        await bed.EditAndWriteAsync(item, new MetadataEdit.AddTag("cat"), Title("Before"));
        await bed.EditAndWriteAsync(item, new MetadataEdit.RemoveTag(TagName.From("cat")), new MetadataEdit.AddTag("dog"), Title("After"));

        var restore = await bed.RestoreAsync(item);
        Assert.Equal(["cat"], bed.TagsOf("a.jpg"));
        Assert.Equal("Before", bed.TitleOf("a.jpg"));

        await bed.UndoAsync(restore);
        Assert.Equal(["dog"], bed.TagsOf("a.jpg"));
        Assert.Equal("After", bed.TitleOf("a.jpg"));
    }

    [Fact]
    public async Task RawPairedLater_GetsThePicturesValues()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var items = await bed.AddAsync(["a.jpg", "a.cr2"]);
        await bed.EditAndWriteAsync(items[0], new MetadataEdit.AddTag("cat"));
        Assert.False(bed.HasSidecar("a.cr2"));

        await bed.PairAsAppAsync(items[1], items[0]);

        Assert.Equal(["cat"], bed.TagsOf("a.cr2"));
    }

    [Fact]
    public async Task RawThatLosesItsPicture_GetsItsOwnValuesBack()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var items = await bed.AddAsync(["a.jpg", "a.cr2"]);
        await bed.AnalyzeAsync(items[1], "raw");
        await bed.AnalyzeAsync(items[0], "cat");
        await bed.PairAsAppAsync(items[1], items[0]);
        Assert.Equal(["cat", "raw"], bed.TagsOf("a.cr2"));

        await bed.LosePictureAsync(items[0]);

        Assert.Equal(["raw"], bed.TagsOf("a.cr2"));
    }

    [Fact]
    public async Task FileThatWasAway_CatchesUpWithTheEdits_WhenItIsBack()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var item = await bed.AddAsync("a.jpg");
        await bed.EditAndWriteAsync(item, new MetadataEdit.AddTag("cat"), Title("Old"));
        File.Move(bed.PathOf("a.jpg"), bed.PathOf("away"));
        item.ChangeStatus(MediaItemStatus.Missing, bed.LibraryBed.Clock.Tick());
        await bed.Library.Items.UpdateFilesAsync([item], Token);
        await bed.EditAndWriteAsync(item, new MetadataEdit.RemoveTag(TagName.From("cat")), new MetadataEdit.AddTag("dog"), Title("New"));
        Assert.Equal(["cat"], bed.TagsOf("a.jpg"));
        Assert.False(bed.State.HasSkipped);

        // Named twice, as a file renamed twice in one batch is.
        File.Move(bed.PathOf("away"), bed.PathOf("a.jpg"));
        await bed.NeedAsync(item);
        await bed.Synchronizer.IdleAsync();

        Assert.Equal(["dog"], bed.TagsOf("a.jpg"));
        Assert.Equal("New", bed.TitleOf("a.jpg"));
    }

    [Fact]
    public async Task FileThatWasAwayUnnoticed_CatchesUpAtTheNextOpening_WithoutANotice()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var item = await bed.AddAsync("a.jpg");
        await bed.EditAndWriteAsync(item, new MetadataEdit.AddTag("cat"), new MetadataEdit.AddTag("dog"));
        var reports = bed.Reports.Count;
        File.Move(bed.PathOf("a.jpg"), bed.PathOf("away"));
        await bed.EditAndWriteAsync(item, new MetadataEdit.RemoveTag(TagName.From("cat")));
        File.Move(bed.PathOf("away"), bed.PathOf("a.jpg"));
        Assert.Equal(reports, bed.Reports.Count);

        await bed.RestartAsync();

        Assert.Equal(["dog"], bed.TagsOf("a.jpg"));
    }

    [Fact]
    public async Task TagsRemovedWhileOff_AreTakenOutWhenTurnedOnAgain_ButNotThoseRemovedBeforeTheFirstTime()
    {
        await using var bed = await SidecarTestBed.CreateAsync(enabled: false);
        var item = await bed.AddAsync("a.jpg");
        await bed.EditAsync([item], new MetadataEdit.AddTag("theirs"), new MetadataEdit.AddTag("cat"), new MetadataEdit.AddTag("dog"));
        await bed.EditAsync([item], new MetadataEdit.RemoveTag(TagName.From("theirs")));
        var writer = new XmpSidecarWriter(new SidecarLocator(), NullLogger<XmpSidecarWriter>.Instance);
        await writer.WriteAsync(bed.PathOf("a.jpg"), new SidecarUpdate { Tags = [TagName.From("theirs")] }, Token);
        await bed.SetEnabledAsync(true);
        Assert.Equal(["cat", "dog", "theirs"], bed.TagsOf("a.jpg"));

        await bed.SetEnabledAsync(false);
        await bed.EditAndWriteAsync(item, new MetadataEdit.RemoveTag(TagName.From("cat")));
        await bed.SetEnabledAsync(true);

        Assert.Equal(["dog", "theirs"], bed.TagsOf("a.jpg"));
    }

    [Fact]
    public async Task TagRespelled_IsRespelledInTheSidecar()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var item = await bed.AddAsync("a.jpg");
        await bed.EditAndWriteAsync(item, new MetadataEdit.AddTag("paris"));

        await bed.EditAndWriteAsync(item, new MetadataEdit.RemoveTag(TagName.From("paris")), new MetadataEdit.AddTag("Paris"));

        Assert.Equal(["Paris"], bed.TagsOf("a.jpg"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TurnedOffOrRemovedDuringTheRun_WritesNoMoreFiles(bool removes)
    {
        await using var bed = await SidecarTestBed.CreateAsync(enabled: false, batchSize: BatchSize);
        var items = await bed.AddAsync([.. Enumerable.Range(0, BatchSize + 1).Select(number => $"{number:D4}.jpg")]);
        await bed.EditAsync(items, new MetadataEdit.AddTag("cat"));
        bed.Writer.Before = async _ =>
        {
            bed.Writer.Before = null;
            if (removes)
            {
                await bed.Library.Jobs.AddJobAsync(
                    new ProcessingJob { Id = Id<ProcessingJob>.New(), Type = IndexedFolders.RemoveJob, Description = "Remove", FolderId = bed.Folder.Id, State = ProcessingJobState.Queued, CreatedAt = DataAccess.LibraryTestBed.Start },
                    [],
                    Token);
            }
            else
            {
                await bed.Library.UpdateSettingsAsync(settings => settings.With(settings.GetSidecarFolder(bed.Folder.Id) with { Mode = SidecarMode.Off }), Token);
            }

            return null;
        };

        await bed.SetEnabledAsync(true);

        // Off stops before the next file, a removal before the next batch.
        Assert.Equal(removes ? BatchSize : 1, bed.Writer.Writes);
    }

    [Theory]
    [InlineData(SidecarMode.On, SidecarMode.On)]
    [InlineData(SidecarMode.SameAsLibrary, SidecarMode.Off)]
    public async Task MergedFolder_KeepsItsOff_UnlessTheOuterOneHasAChoice(SidecarMode outer, SidecarMode expected)
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        await bed.SetModeAsync(outer);
        var inner = await bed.AddInnerFolderAsync("2020", "b.jpg", SidecarMode.Off);
        await bed.EditAsync([inner], new MetadataEdit.AddTag("cat"));
        var later = await bed.AddAsync("a.jpg");
        await bed.EditAndWriteAsync(later, new MetadataEdit.AddTag("dog"));
        Assert.False(bed.HasSidecar("2020/b.jpg"));

        await bed.MergeInnerFolderAsync(inner, "2020");
        await bed.Synchronizer.IdleAsync();

        Assert.Equal(expected, bed.State.Mode);
        Assert.Equal(expected == SidecarMode.On, bed.HasSidecar("2020/b.jpg"));
        Assert.DoesNotContain(bed.Library.Library.Settings.SidecarFolders, folder => folder.FolderId == inner.FolderId);
    }

    [Fact]
    public async Task FolderMergedDuringTheRun_HasItsItemsWrittenToo()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var inner = await bed.AddInnerFolderAsync("2020", "b.jpg", SidecarMode.Off);
        await bed.EditAsync([inner], new MetadataEdit.AddTag("cat"));
        var item = await bed.AddAsync("a.jpg");
        await bed.SetModeAsync(SidecarMode.On);
        bed.Writer.Before = async _ =>
        {
            bed.Writer.Before = null;
            await bed.MergeInnerFolderAsync(inner, "2020");
            return null;
        };

        await bed.EditAndWriteAsync(item, new MetadataEdit.AddTag("dog"));

        Assert.Equal(["cat"], bed.TagsOf("2020/b.jpg"));
        Assert.False(bed.State.WritesAll);
    }

    [Fact]
    public async Task LibraryMerge_WritesTheImportedValues()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        await using var source = await SidecarTestBed.CreateAsync(enabled: false);
        using var output = new TemporaryFolder();
        var item = await bed.AddAsync("a.jpg");
        await bed.EditAndWriteAsync(item, new MetadataEdit.AddTag("dog"));
        var from = await source.AddAsync("a.jpg");
        await source.Library.Metadata.AddTagAsync([from.Id], TagName.From("beach"), Token);
        var package = output.Combine("library.mfcpackage");
        await source.Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, package, cancellationToken: Token);

        await bed.Library.PackageMerger.MergeAsync(package, [new PackageMergePair(from.Id.Value, item.Id)], cancellationToken: Token);
        await bed.Synchronizer.IdleAsync();

        Assert.Equal(["beach", "dog"], bed.TagsOf("a.jpg"));
    }

    [Fact]
    public async Task FileMovedOutsideTheApp_GetsASidecarAtItsNewPath_AndTheOldOneStays()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var item = await bed.AddAsync("a.jpg");
        await bed.EditAndWriteAsync(item, new MetadataEdit.AddTag("cat"));

        await bed.MoveAsync(item, "b.jpg");

        Assert.Equal(["cat"], bed.TagsOf("b.jpg"));
        Assert.True(bed.HasSidecar("a.jpg"));
    }

    [Fact]
    public async Task AnotherFolderThatIsAway_NeitherHoldsThePositionBack_NorRepeatsTheWrites()
    {
        // The library's other folder doesn't exist on the disk.
        await using var bed = await SidecarTestBed.CreateAsync();
        Assert.Equal(2, (await bed.Library.Folders.GetAllAsync(Token)).Count);
        var items = await bed.AddAsync(["a.jpg", "b.jpg"]);
        await bed.EditAndWriteAsync(items[0], new MetadataEdit.AddTag("cat"));
        Assert.Equal(await bed.Library.SidecarChanges.GetLatestPositionAsync(Token), bed.State.Position);

        var before = bed.Writer.Writes;
        await bed.EditAndWriteAsync(items[1], new MetadataEdit.AddTag("dog"));

        Assert.DoesNotContain(bed.Writer.Paths.Skip(before), path => path.EndsWith("a.jpg", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(SidecarWriteResult.AccessDenied)]
    [InlineData(SidecarWriteResult.InUse)]
    public async Task SkippedFiles_AreCheckedAgainWhenTheLibraryIsReopened_AndOnlyThen(SidecarWriteResult result)
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var items = await bed.AddAsync(["a.jpg", "b.jpg"]);
        bed.Writer.Before = path => Task.FromResult<SidecarWriteResult?>(path.EndsWith("a.jpg", StringComparison.Ordinal) ? result : null);
        await bed.EditAndWriteAsync(items[0], new MetadataEdit.AddTag("cat"));
        Assert.True(bed.State.HasSkipped);
        Assert.False(bed.HasSidecar("a.jpg"));
        var first = bed.Writer.Writes;

        bed.Writer.Before = null;
        await bed.EditAndWriteAsync(items[1], new MetadataEdit.AddTag("dog"));
        Assert.DoesNotContain(bed.Writer.Paths.Skip(first), path => path.EndsWith("a.jpg", StringComparison.Ordinal));

        await bed.RestartAsync();
        Assert.Equal(["cat"], bed.TagsOf("a.jpg"));
        Assert.False(bed.State.HasSkipped);

        var before = bed.Writer.Writes;
        await bed.RestartAsync();
        Assert.Equal(before, bed.Writer.Writes);
    }

    [Fact]
    public async Task TagRemovedWhileItsSidecarWasSkipped_IsTakenOutAtTheNextOpening()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var item = await bed.AddAsync("a.jpg");
        await bed.EditAndWriteAsync(item, new MetadataEdit.AddTag("beach"), new MetadataEdit.AddTag("sea"));
        bed.Writer.Before = _ => Task.FromResult<SidecarWriteResult?>(SidecarWriteResult.InUse);
        await bed.EditAndWriteAsync(item, new MetadataEdit.RemoveTag(TagName.From("beach")));
        Assert.Equal(["beach", "sea"], bed.TagsOf("a.jpg"));

        bed.Writer.Before = null;
        await bed.RestartAsync();

        Assert.Equal(["sea"], bed.TagsOf("a.jpg"));
    }

    [Fact]
    public async Task SkippedFiles_AreRemembered_WhenTheAppClosesDuringALaterBatch()
    {
        await using var bed = await SidecarTestBed.CreateAsync(batchSize: BatchSize);
        var items = await bed.AddAsync([.. Enumerable.Range(0, BatchSize + 1).Select(number => $"{number:D4}.jpg")]);

        // Read from the history alone: items named by the app are written before the first batch is stored.
        await bed.CloseAsync();
        foreach (var item in items)
        {
            await bed.EditWhileClosedAsync(item, new MetadataEdit.AddTag("cat"));
        }

        var first = 0;
        bed.Writer.Before = _ => Interlocked.Increment(ref first) switch
        {
            1 => Task.FromResult<SidecarWriteResult?>(SidecarWriteResult.AccessDenied),
            > BatchSize => new TaskCompletionSource<SidecarWriteResult?>().Task,
            _ => Task.FromResult<SidecarWriteResult?>(null),
        };

        var held = bed.RestartAsync();
        await TestWait.UntilAsync(() => bed.Writer.Writes > BatchSize, () => $"{bed.Writer.Writes} writes started");
        await bed.CloseAsync();
        await held;
        Assert.True(bed.State.HasSkipped);

        bed.Writer.Before = null;
        await bed.RestartAsync();

        Assert.All(items, item => Assert.True(bed.HasSidecar(item.Path.Value)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DiskFull_StopsTheRun_AndTheChangesWaitForTheNext(bool writesAll)
    {
        await using var bed = await SidecarTestBed.CreateAsync(enabled: !writesAll);
        var items = await bed.AddAsync(["a.jpg", "b.jpg", "c.jpg"]);
        if (!writesAll)
        {
            await bed.EditAsync(items, new MetadataEdit.AddTag("old"));
            await bed.Synchronizer.IdleAsync();
        }

        await bed.CloseAsync();
        var before = bed.Writer.Writes;
        var position = bed.State.Position;
        bed.Writer.Before = _ => Task.FromResult<SidecarWriteResult?>(SidecarWriteResult.DiskFull);
        await bed.EditWhileClosedAsync(items[0], new MetadataEdit.AddTag("cat"));
        await bed.EditWhileClosedAsync(items[1], new MetadataEdit.AddTag("cat"));
        await bed.RestartAsync(() => bed.Library.UpdateSettingsAsync(settings => settings with { SidecarsEnabled = true }, Token));
        Assert.Equal(before + 1, bed.Writer.Writes);
        Assert.True(Assert.Single(bed.Reports[^1].Folders).IsDiskFull);
        Assert.True(writesAll ? bed.State.WritesAll : bed.State.Position == position);
        Assert.Equal(1, bed.Activities[^1].Counts![ActivityCounts.Failed]);

        bed.Writer.Before = null;
        await bed.EditAndWriteAsync(items[2], new MetadataEdit.AddTag("cat"));

        Assert.All(items, item => Assert.Contains("cat", bed.TagsOf(item.Path.Value)));
        Assert.False(bed.State.WritesAll);
    }

    [Fact]
    public async Task ReadOnlyAndDamagedSidecars_AreCountedAndSkipped_AndTheOthersWritten()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var items = await bed.AddAsync(["damaged.jpg", "good.jpg", "locked.jpg"]);
        await File.WriteAllTextAsync(bed.PathOf("damaged.jpg") + ".xmp", "<not xmp", Token);
        await bed.EditAsync([items[2]], new MetadataEdit.AddTag("old"));
        await bed.Synchronizer.IdleAsync();
        var locked = bed.PathOf("locked.jpg") + ".xmp";
        File.SetAttributes(locked, FileAttributes.ReadOnly);
        try
        {
            await bed.EditAsync(items, new MetadataEdit.AddTag("cat"));
            await bed.Synchronizer.IdleAsync();
        }
        finally
        {
            File.SetAttributes(locked, FileAttributes.Normal);
        }

        Assert.Equal(["cat"], bed.TagsOf("good.jpg"));
        Assert.Equal("<not xmp", await File.ReadAllTextAsync(bed.PathOf("damaged.jpg") + ".xmp", Token));
        var problems = bed.Reports.SelectMany(report => report.Folders).Where(folder => folder.HasProblems).ToList();
        Assert.Contains(problems, tally => (tally.ReadOnly, tally.Damaged, tally.Failed) == (1, 1, 0));
        var activity = bed.Activities.First(entry => entry.Severity == ActivitySeverity.Warning);
        Assert.Equal((ActivityEventType.Sidecars, bed.Folder.Id), (activity.Type, activity.FolderId));
        Assert.Equal((1, 1), (activity.Counts![ActivityCounts.SidecarsReadOnly], activity.Counts[ActivityCounts.SidecarsDamaged]));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(SidecarFolderWriter.MaxAttempts, false)]
    public async Task SidecarOpenElsewhere_IsTriedAgain_ThenCountedAsFailed(int refusals, bool isWritten)
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var item = await bed.AddAsync("a.jpg");
        bed.Writer.Before = _ => Task.FromResult<SidecarWriteResult?>(bed.Writer.Writes <= refusals ? SidecarWriteResult.InUse : null);

        await bed.EditAndWriteAsync(item, new MetadataEdit.AddTag("cat"));

        // A late notification can start a second run, which then succeeds, so the first report counts.
        var first = Assert.Single(bed.Reports[0].Folders);
        Assert.Equal(isWritten ? (1, 0) : (0, 1), (first.Written, first.Failed));
    }

    [Fact]
    public async Task Edits_WaitForAPause_ButNotLongerThanTheLimit()
    {
        await using var bed = await SidecarTestBed.CreateAsync(timing: new SidecarTiming(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(30)));
        var clock = bed.LibraryBed.Clock;
        var item = await bed.AddAsync("a.jpg");
        for (var second = 0; second < 30; second += 2)
        {
            await bed.EditAsync([item], new MetadataEdit.AddTag($"tag {second}"));
            Assert.Equal(0, bed.Writer.Writes);
            await TestWait.UntilAsync(() => clock.ActiveTimerCount > 0, () => "the synchronizer doesn't wait");
            clock.Advance(TimeSpan.FromSeconds(2));
        }

        await TestWait.UntilAsync(() => bed.Writer.Writes > 0, () => "nothing was written after 30 seconds");
    }

    [Fact]
    public Task BulkTagging_WritesCorrectSidecars_WithoutHoldingUpTheEdits() => CheckBulkTaggingAsync(50);

    // About 6 s on the developer machine, a minute on CI.
    [Fact]
    [Large]
    public Task BulkTagging_1000Items_WritesCorrectSidecars_WithoutHoldingUpTheEdits() => CheckBulkTaggingAsync(1000);

    private static async Task CheckBulkTaggingAsync(int count)
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var items = await bed.AddAsync([.. Enumerable.Range(0, count).Select(number => $"album{number % 10}/{number:D4}.jpg")]);
        var media = Directory.GetFiles(bed.Root, "*.jpg", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        var gate = new TaskCompletionSource<SidecarWriteResult?>();
        bed.Writer.Before = _ => gate.Task;

        // The first write is held for as long as the edits take, so they can't be waiting for the sidecars.
        await bed.EditAsync(items, new MetadataEdit.AddTag("holiday"), Title("Trip"));
        await bed.EditAsync(items, new MetadataEdit.AddTag("sea"));
        await TestWait.UntilAsync(() => bed.Writer.Writes == 1, () => $"{bed.Writer.Writes} writes started");
        var watch = Stopwatch.StartNew();
        gate.SetResult(null);
        await bed.Synchronizer.IdleAsync();
        TestContext.Current.TestOutputHelper?.WriteLine($"{count} items: {watch.ElapsedMilliseconds} ms, {bed.Writer.Writes} writes");

        Assert.All(items, item =>
        {
            Assert.Equal(["holiday", "sea"], bed.TagsOf(item.Path.Value));
            Assert.Equal("Trip", bed.TitleOf(item.Path.Value));
        });
        Assert.All(media, file => Assert.Equal(file.Value, Hash(file.Key)));
        Assert.Equal(2 * count, Directory.GetFiles(bed.Root, "*", SearchOption.AllDirectories).Length);
        if (TestPerformance.Enabled)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"Writing took {watch.Elapsed}");
        }

        // All of them once more, with their history, though nothing changed.
        var written = bed.Activities.Count;
        await bed.SetModeAsync(SidecarMode.Off);
        watch.Restart();
        await bed.SetModeAsync(SidecarMode.On);
        TestContext.Current.TestOutputHelper?.WriteLine($"{count} up-to-date items checked: {watch.ElapsedMilliseconds} ms");
        Assert.Equal(written, bed.Activities.Count);
    }

    private static MetadataEdit Title(string text) => new MetadataEdit.SetField(DescriptiveField.Title, FieldValue.FromText(text));

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    // Through the app's own deletion, either all of it or everything older than now.
    private static async Task ForgetHistoryAsync(SidecarTestBed bed, bool clears)
    {
        var now = bed.LibraryBed.Clock.Tick() + TimeSpan.FromDays(1);
        _ = clears
            ? await bed.Library.MetadataHistory.ClearAsync(bed.Library.Library, now, Token)
            : await bed.Library.MetadataHistory.PruneAsync(now, Token);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100", Justification = "The tests pass constant SQL and IDs.")]
    private static async Task ExecuteAsync(SidecarTestBed bed, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={bed.LibraryBed.Temporary.DatabasePath}");
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(Token);
    }
}
