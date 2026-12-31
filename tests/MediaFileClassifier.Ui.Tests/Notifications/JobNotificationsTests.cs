using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Navigation;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.UseCases.Analysis.Pipeline;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Import;
using MediaFileClassifier.UseCases.Monitoring;

namespace MediaFileClassifier.Ui.Tests.Notifications;

/// <summary>
/// Tests for <see cref="JobNotifications"/>: one summary per finished job (E15-S01-T02).
/// </summary>
public sealed class JobNotificationsTests
{
    private readonly FakeJobProgress progress = new();
    private readonly List<Notification> raised = [];
    private readonly JobNotifications jobs;
    private readonly MonitoringTally tally = new();

    public JobNotificationsTests()
    {
        var service = new NotificationService(new InMemorySettingsStore(), action => action());
        service.Raised += (_, notification) => raised.Add(notification);
        jobs = new JobNotifications(progress, service, TestLocalizer.EnUs(), tally: tally, settings: new InMemorySettingsStore());
        jobs.Start();
        jobs.Start();
    }

    [Fact]
    public void AnImportOfAThousandItems_RaisesExactlyOneNotification_WithItsAction()
    {
        progress.Finish(Finished(ImportStages.ImportJob, ProcessingJobState.Completed, Stage("discover", 1, 1, 0, whole: true), Stage("fingerprint", 1_000, 1_000, 0), Stage("media", 1_000, 1_000, 0)));

        var notification = Assert.Single(raised);
        Assert.Equal($"Imported {Format.Number(1_000)} files", notification.Message);
        Assert.Equal(NotificationSeverity.Success, notification.Severity);
        Assert.Equal(new NotificationAction("Show imported items", JobNotifications.ImportedItemsCommand) { IsLasting = true }, notification.Action);
    }

    [Theory]
    [InlineData(ProcessingJobState.Completed, 0)]
    [InlineData(ProcessingJobState.Failed, 5)]
    public void TheEndOfAJob_IsKept_WithTheLibraryItRanIn(ProcessingJobState state, int failed)
    {
        var library = new FakeBrowserSession().Current!;

        progress.Finish(Finished(ImportStages.ImportJob, state, Stage("fingerprint", 5, 5 - failed, failed)) with { Library = library });

        var notification = Assert.Single(raised);
        Assert.True(notification.IsKept);
        Assert.Equal(new NotificationLibrary(library.Library.Id, library.Layout.RootDirectory), notification.Library);
    }

    [Theory]
    [InlineData(ImportStages.ImportJob, 5, 0, "Import finished", "5 imported")]
    [InlineData(ImportStages.ImportJob, 3, 2, "Import finished", "3 imported, 2 failed")]
    [InlineData(ImportStages.ImportJob, 0, 5, "Import failed", "5 failed")]
    [InlineData(AnalysisStages.AnalysisJob, 5, 0, "Analysis finished", "5 analysed")]
    [InlineData(AnalysisStages.AnalysisJob, 0, 5, "Analysis failed", "5 failed")]
    public void WindowsGetsATitleAndTheParts_AndHowLongItTook(string type, int done, int failed, string title, string details)
    {
        var state = done == 0 ? ProcessingJobState.Failed : ProcessingJobState.Completed;

        progress.Finish(Finished(type, state, Stage("fingerprint", 5, done, failed)) with { Elapsed = TimeSpan.FromSeconds(42) });

        var notification = Assert.Single(raised);
        Assert.Equal((title, details), (notification.Title, notification.Details));
        Assert.Equal(TimeSpan.FromSeconds(42), notification.Duration);
    }

    [Fact]
    public void ASingleItem_UsesTheSingularText()
    {
        progress.Finish(Finished(ImportStages.ImportJob, ProcessingJobState.Completed, Stage("fingerprint", 1, 1, 0)));

        Assert.Equal("Imported 1 file", Assert.Single(raised).Message);
    }

    [Fact]
    public void AnImportWithFailures_IsAWarning_WithViewFailedItems()
    {
        progress.Finish(Finished(ImportStages.ImportJob, ProcessingJobState.Completed, Stage("fingerprint", 1_240, 1_237, 3)));

        var notification = Assert.Single(raised);
        Assert.Equal($"Import finished: {Format.Number(1_237)} imported, 3 failed", notification.Message);
        Assert.Equal(NotificationSeverity.Warning, notification.Severity);
        Assert.Equal(new NotificationAction("View failed items", ProcessingCommands.OpenQueue) { IsLasting = true }, notification.Action);
    }

    [Fact]
    public void AJobWhoseEveryItemFailed_IsAnError()
    {
        progress.Finish(Finished(ImportStages.ImportJob, ProcessingJobState.Failed, Stage("fingerprint", 5, 0, 5)));

        var notification = Assert.Single(raised);
        Assert.Equal(NotificationSeverity.Error, notification.Severity);
        Assert.Equal("Import failed: no item could be imported (5 failed)", notification.Message);
    }

    [Fact]
    public void AStagedAnalysisJob_SaysItsResultsAreReadyToReview_WithOpenNewSuggestions()
    {
        progress.Finish(new JobFinishedEventArgs(
            new JobProgress(Id<ProcessingJob>.New(), AnalysisStages.AnalysisJob, "Analyze 1240 items" + AnalysisStages.StagedSuffix, [Stage("describer", 1_240, 1_240, 0)], null),
            ProcessingJobState.Completed));

        var notification = Assert.Single(raised);
        Assert.Equal($"{Format.Number(1_240)} staged results are ready to review", notification.Message);
        Assert.Equal(new NotificationAction("Open New suggestions", NavigationCommands.ShowNewSuggestions) { IsLasting = true }, notification.Action);
    }

    [Fact]
    public void AStagedAnalysisJob_WithFailures_KeepsOpenNewSuggestions()
    {
        progress.Finish(new JobFinishedEventArgs(
            new JobProgress(Id<ProcessingJob>.New(), AnalysisStages.AnalysisJob, "Analyze 10 items" + AnalysisStages.StagedSuffix, [Stage("describer", 10, 7, 3)], null),
            ProcessingJobState.Completed));

        var notification = Assert.Single(raised);
        Assert.Equal(("7 results staged, 3 failed. They wait in New suggestions.", NotificationSeverity.Warning), (notification.Message, notification.Severity));
        Assert.Equal(new NotificationAction("Open New suggestions", NavigationCommands.ShowNewSuggestions) { IsLasting = true }, notification.Action);
    }

    [Fact]
    public void AnAnalysisJob_ReportsItsItemsOnce_AcrossItsAnalyzerStages()
    {
        progress.Finish(Finished(AnalysisStages.AnalysisJob, ProcessingJobState.Completed, Stage("embedding", 1_240, 1_240, 0), Stage("describer", 1_240, 1_240, 0), Stage("ocr", 900, 900, 0)));

        var notification = Assert.Single(raised);
        Assert.Equal($"Analysis finished: {Format.Number(1_240)} items", notification.Message);
        Assert.Null(notification.Action);
    }

    [Fact]
    public void AnAnalysisWithFailures_CapsFailuresAcrossStagesAtTheItemCount()
    {
        progress.Finish(Finished(AnalysisStages.AnalysisJob, ProcessingJobState.Completed, Stage("embedding", 10, 6, 4), Stage("describer", 10, 6, 4), Stage("ocr", 10, 2, 8)));

        var notification = Assert.Single(raised);
        Assert.Equal("Analysis failed: no item could be analysed (10 failed)", notification.Message);
        Assert.Equal(NotificationSeverity.Error, notification.Severity);
    }

    [Theory]
    [InlineData("fullhash")]
    [InlineData("rescan")]
    [InlineData("cleanup")]
    public void OtherJobTypes_SayNothing(string type)
    {
        progress.Finish(Finished(type, ProcessingJobState.Completed, Stage("stage", 10, 10, 0)));

        Assert.Empty(raised);
    }

    [Fact]
    public void AJobWithNoItems_SaysNothing()
    {
        progress.Finish(Finished(ImportStages.ImportJob, ProcessingJobState.Completed, Stage("discover", 1, 1, 0, whole: true)));

        Assert.Empty(raised);
    }

    [Fact]
    public void TwoJobs_RaiseTwoNotifications()
    {
        progress.Finish(Finished(ImportStages.ImportJob, ProcessingJobState.Completed, Stage("fingerprint", 3, 3, 0)));
        progress.Finish(Finished(AnalysisStages.AnalysisJob, ProcessingJobState.Completed, Stage("embedding", 3, 3, 0)));

        Assert.Equal(2, raised.Count);
    }

    [Fact]
    public void AMonitoredBatchOfNewFiles_NamesTheFolder_AndRaisesOnlyThatNotification()
    {
        var finished = Finished(ImportStages.ImportJob, ProcessingJobState.Completed, Stage("fingerprint", 12, 12, 0));
        tally.Add(finished.Progress.JobId, new MonitoringCounts(12, 0, 0, 0, @"D:\Camera Uploads"));
        progress.Finish(finished);

        var notification = Assert.Single(raised);
        Assert.Equal("12 new items imported from Camera Uploads", notification.Message);
        Assert.Equal(NotificationSeverity.Info, notification.Severity);
    }

    [Fact]
    public void AMonitoredBatchOfMixedChanges_ListsEachKind()
    {
        var finished = Finished(ImportStages.ImportJob, ProcessingJobState.Completed, Stage("fingerprint", 9, 9, 0));
        tally.Add(finished.Progress.JobId, new MonitoringCounts(9, 2, 0, 1, @"D:\Camera Uploads"));
        progress.Finish(finished);

        Assert.Equal("12 changes in Camera Uploads: 9 new, 2 updated, 1 missing", Assert.Single(raised).Message);
    }

    [Fact]
    public void AMonitoredBatchBelowTheThreshold_SaysNothing()
    {
        var finished = Finished(ImportStages.ImportJob, ProcessingJobState.Completed, Stage("fingerprint", 9, 9, 0));
        tally.Add(finished.Progress.JobId, new MonitoringCounts(9, 0, 0, 0, @"D:\Camera Uploads"));
        progress.Finish(finished);

        Assert.Empty(raised);
    }

    private static StageProgress Stage(string stage, int total, int done, int failed, bool whole = false) => new(stage, total, done, failed, whole);

    private static JobFinishedEventArgs Finished(string type, ProcessingJobState state, params StageProgress[] stages) =>
        new(new JobProgress(Id<ProcessingJob>.New(), type, "A job", stages, null), state);
}
