using MediaFileClassifier.Domain.Activity;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Activity;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Import;
using MediaFileClassifier.Ui.ViewModels.Activity;
using MediaFileClassifier.UseCases.Activity;
using MediaFileClassifier.UseCases.Activity.RecordActivity;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Outcome = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.PackageMatchOutcome;

namespace MediaFileClassifier.Ui.Tests.Import;

/// <summary>The ways to the report and Undo: the Activity row and Library &gt; Last import report.</summary>
public sealed class ImportEntryPointTests : IAsyncLifetime
{
    private readonly Navigator navigator = new();
    private ImportReportTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static DateTimeOffset Finished => ImportReportTestBed.T0.AddMinutes(1);

    public async ValueTask InitializeAsync() => bed = await ImportReportTestBed.CreateAsync(fullStack: true);

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Theory]
    [InlineData(true, 1, true, true)]
    [InlineData(true, 15, true, false)]
    [InlineData(false, 1, true, false)]
    public Task ActivityRow_OfTheCurrentImport_OffersTheReport_AndUndoWhileItCan(bool hasBackup, int daysAfter, bool report, bool undo) => TestApp.RunAsync(async () =>
    {
        bed.HasBackup = hasBackup;
        await bed.ReplaceAsync([ImportReportTestBed.Item(1, Outcome.Unmatched)]);
        await RecordAsync(Finished, undone: false);

        var row = await RowAsync(Finished.AddDays(daysAfter));

        Assert.Equal((report, undo), (row.CanOpenReport, row.CanUndoImport));
    });

    [Theory]
    [InlineData(1, false)]
    [InlineData(0, true)]
    public Task ActivityRow_OfAnotherImport_OrOfAnUndo_OffersNeither(int minutesEarlier, bool undone) => TestApp.RunAsync(async () =>
    {
        bed.HasBackup = true;
        await bed.ReplaceAsync([ImportReportTestBed.Item(1, Outcome.Unmatched)]);
        await RecordAsync(Finished.AddMinutes(-minutesEarlier), undone);

        var row = await RowAsync(Finished);

        Assert.Equal((false, false), (row.CanOpenReport, row.CanUndoImport));
    });

    [Fact]
    public Task ActivityRow_Buttons_ShowTheReport_ClosingTheLog_AndAskToUndo() => TestApp.RunAsync(async () =>
    {
        bed.HasBackup = true;
        await bed.ReplaceAsync([ImportReportTestBed.Item(1, Outcome.Unmatched)]);
        await RecordAsync(Finished, undone: false);
        var closed = 0;
        var row = await RowAsync(Finished, log => log.CloseRequested += (_, _) => closed++);

        row.UndoImportCommand!.Execute(null);
        row.OpenReportCommand!.Execute(null);

        Assert.Equal(["undo", "report"], navigator.Asked);
        Assert.Equal(1, closed);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task LastImportReport_IsEnabledWhileAReportExists(bool hasReport) => TestApp.RunAsync(async () =>
    {
        if (hasReport)
        {
            await bed.ReplaceAsync([ImportReportTestBed.Item(1, Outcome.Unmatched)]);
        }

        var command = bed.App.Services.GetRequiredService<CommandRegistry>()[ImportMetadataCommands.LastReport];

        await TestWait.UntilAsync(() => command.IsEnabled == hasReport, () => $"enabled: {command.IsEnabled}");
    });

    private Task RecordAsync(DateTimeOffset finishedAt, bool undone)
    {
        var counts = new Dictionary<string, long>
        {
            [ActivityCounts.MetadataImport] = finishedAt.ToUnixTimeMilliseconds(),
            [undone ? ActivityCounts.Undone : ActivityCounts.Matched] = 1,
        };
        return bed.App.Services.GetRequiredService<ISender>().Send(new RecordActivityCommand(ActivityEventType.LibraryImport, Counts: counts), Token);
    }

    private async Task<ActivityRowViewModel> RowAsync(DateTimeOffset now, Action<ActivityLogViewModel>? watch = null)
    {
        var log = new ActivityLogViewModel(
            bed.App.Services.GetRequiredService<ISender>(),
            bed.App.Services.GetRequiredService<ActivityChanges>(),
            TestLocalizer.EnUs(),
            new Clock(now),
            navigator,
            post: action => action(),
            session: bed.App.Services.GetRequiredService<ILibrarySession>());
        watch?.Invoke(log);
        await log.RefreshAsync();
        return log.Rows.Single(row => row.Entry?.Event.Type == ActivityEventType.LibraryImport);
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Navigator : IActivityNavigator
    {
        public List<string> Asked { get; } = [];

        public void ShowFolder(Id<IndexedFolder> folderId) => Asked.Add("folder");

        public void ShowImportReport() => Asked.Add("report");

        public void UndoImport() => Asked.Add("undo");
    }
}
