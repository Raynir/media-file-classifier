using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Tests.Search;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Metadata.History.Pruning;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// When the history is pruned, and its setting (MFC-533).
/// </summary>
public sealed class MetadataHistoryPrunerTests : IAsyncLifetime
{
    private LibraryTestBed bed = null!;
    private TestSession session = null!;
    private MetadataHistoryPruner pruner = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private HistorySettingsHandlers Handlers => new(session, bed.Clock, pruner);

    public async ValueTask InitializeAsync()
    {
        bed = await LibraryTestBed.CreateAsync();
        bed.PrunesHistory = true;
        session = new TestSession(bed.Library);
        pruner = new MetadataHistoryPruner(session, bed.Clock, new LibraryWorkRegistry(), NullLogger<MetadataHistoryPruner>.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        pruner.Dispose();
        await bed.DisposeAsync();
    }

    [Fact]
    public async Task Pruner_RunsAfterTheLibraryOpens_AndEveryDay_AndStopsWithTheLibrary()
    {
        await EditAsync("A");
        bed.Clock.Advance(TimeSpan.FromDays(364));
        await EditAsync("B");
        var timers = bed.Clock.ActiveTimerCount;
        pruner.Start();
        await NextWaitAsync();
        bed.Clock.Advance(MetadataHistoryPruner.StartDelay);
        await NextWaitAsync();
        Assert.Equal(2, await CountAsync());

        bed.Clock.Advance(MetadataHistoryPruner.Interval + TimeSpan.FromHours(1));
        await TestWait.UntilAsync(_ => CountAsync(), count => count == 1, count => $"{count} operations are left");

        await session.SetCurrentAsync(null);
        await TestWait.UntilAsync(() => bed.Clock.ActiveTimerCount == timers, () => "the pruner still waits");

        Task NextWaitAsync() => TestWait.UntilAsync(() => bed.Clock.ActiveTimerCount == timers + 1, () => "the pruner does not wait");
    }

    [Fact]
    public async Task SetRetention_IsStored_AndDeletesWhatIsTooOldNow()
    {
        await EditAsync("A");
        bed.Clock.Advance(TimeSpan.FromDays(40));
        await EditAsync("B");

        Assert.Equal(1, await Handlers.Handle(new CountPrunableHistoryQuery(HistoryRetention.ThirtyDays), Token));
        Assert.Equal(0, await Handlers.Handle(new CountPrunableHistoryQuery(HistoryRetention.Forever), Token));
        Assert.Equal(2, await Handlers.Handle(new CountPrunableHistoryQuery(null), Token));
        await Handlers.Handle(new SetHistoryRetentionCommand(HistoryRetention.ThirtyDays), Token);

        Assert.Equal(1, await CountAsync());
        await bed.ReopenAsync();
        Assert.Equal(HistoryRetention.ThirtyDays, bed.Library.Library.Settings.HistoryRetention);
    }

    [Fact]
    public async Task Clear_DeletesEverything_AndTheHistoryStartsNow()
    {
        await EditAsync("A");
        bed.Clock.Advance(TimeSpan.FromDays(1));
        await Handlers.Handle(new ClearHistoryCommand(), Token);

        Assert.Equal(0, await CountAsync());
        await bed.ReopenAsync();
        Assert.Equal(bed.Clock.GetUtcNow(), bed.Library.Library.HistoryStartedAt);
        Assert.Equal(HistoryRetention.OneYear, bed.Library.Library.Settings.HistoryRetention);
    }

    [Fact]
    public async Task Clear_ThatDoesNotHappen_KeepsTheHistoryAndItsDate()
    {
        await EditAsync("A");
        var started = bed.Library.Library.HistoryStartedAt;
        bed.Clock.Advance(TimeSpan.FromDays(1));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Handlers.Handle(new ClearHistoryCommand(), new CancellationToken(canceled: true)));

        Assert.Equal((1, started), (await CountAsync(), bed.Library.Library.HistoryStartedAt));
        await bed.ReopenAsync();
        Assert.Equal(started, bed.Library.Library.HistoryStartedAt);
    }

    [Theory]
    [InlineData(HistoryRetention.ThirtyDays, "2026-02-28")]
    [InlineData(HistoryRetention.NinetyDays, "2025-12-30")]
    [InlineData(HistoryRetention.OneYear, "2025-03-30")]
    [InlineData(HistoryRetention.TwoYears, "2024-03-30")]
    [InlineData(HistoryRetention.Forever, null)]
    public void Cutoff_FollowsTheSetting(HistoryRetention retention, string? day) =>
        Assert.Equal(day, retention.CutoffAt(new DateTimeOffset(2026, 3, 30, 12, 0, 0, TimeSpan.Zero))?.ToString("yyyy-MM-dd", null));

    private async Task EditAsync(string title)
    {
        var item = bed.NewItem(title[0]);
        await bed.Library.Items.AddRangeAsync([item], Token);
        await bed.Library.Metadata.UpdateManyAsync(
            [item.Id],
            new MetadataOperation(MetadataOperationKind.Edit),
            metadata =>
            {
                metadata.EditValue(DescriptiveField.Title, FieldValue.FromText(title), bed.Clock.GetUtcNow());
                return true;
            },
            cancellationToken: Token);
    }

    private async Task<int> CountAsync() => (await bed.Library.MetadataHistory.GetOperationsAsync([MetadataOperationKind.Edit], 0, 10, Token)).Count;
}
