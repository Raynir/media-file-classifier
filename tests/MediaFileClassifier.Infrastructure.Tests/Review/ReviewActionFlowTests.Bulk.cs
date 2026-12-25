using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using System.Diagnostics;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Testing.Sizing;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Review.ReviewItems;
using MediaFileClassifier.UseCases.Review.UndoReviewAction;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Infrastructure.Tests.Review;

/// <summary>
/// Tests for the bulk review actions (E08-S03-T05): 1,000 items are accepted off the caller's thread in short batches with
/// steady progress, and Stop keeps what was stored, which is one undo entry.
/// </summary>
public sealed partial class ReviewActionFlowTests
{
    [Large]
    [Fact]
    public async Task BulkAccept_OfAThousandItems_RunsInShortBatches_WithSteadyProgress()
    {
        var items = await SeedAsync(1000);
        var progress = new SteadyProgress();

        var watch = Stopwatch.StartNew();
        var result = await Task.Run(() => bed.Sender.Send(new ReviewItemsCommand(items, ReviewAction.Accept, progress), Token), Token);
        watch.Stop();

        Assert.Equal(1000, result.ReviewedItemIds.Count);
        Assert.Equal(1000, progress.Last);

        // The UI only hears progress; a gap is one batch of 100 in one transaction. Asserted only with MFC_PERF_TESTS=1 (TestPerformance): shared CI runners are too slow and uneven.
        TestContext.Current.SendDiagnosticMessage($"Accept 1,000: {watch.ElapsedMilliseconds} ms, longest progress gap {progress.LongestGap.TotalMilliseconds:F0} ms");
        if (TestPerformance.Enabled)
        {
            Assert.True(progress.LongestGap < TimeSpan.FromSeconds(2), $"Longest gap {progress.LongestGap}");
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"Took {watch.Elapsed}");
        }
    }

    [Fact]
    public async Task BulkAccept_IsWorkThatALibrarySwitchStops_AndWaitsFor()
    {
        var items = await SeedAsync(3);
        var work = bed.Services.GetRequiredService<LibraryWorkRegistry>();
        Task<IDisposable>? closing = null;
        var progress = new SynchronousProgress(count => closing ??= work.StopAsync(bed.Open));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bed.Sender.Send(new ReviewItemsCommand(items, ReviewAction.Accept, progress), Token));

        using var stopped = await closing!.WaitAsync(TestWait.DefaultTimeout, Token);
        Assert.Empty(work.GetRunning(bed.Open));
        Assert.Null((await bed.Open.Items.GetAsync(items[0], Token))!.ReviewOutcome);
    }

    [Fact]
    public async Task BulkReject_Stopped_KeepsTheStoredBatches_AsOneUndoEntry()
    {
        var items = await SeedAsync(250);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var stopping = new SynchronousProgress(count =>
        {
            if (count == 150)
            {
                stop.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bed.Sender.Send(new ReviewItemsCommand(items, ReviewAction.Reject, stopping), stop.Token));

        var stack = bed.Services.GetRequiredService<ReviewUndoStack>();
        Assert.Equal(1, stack.Count);
        var entry = stack.Last!;
        Assert.Equal(ReviewUndoAction.Reject, entry.Action);
        var rejected = new List<Id<MediaItem>>();
        foreach (var id in items)
        {
            if ((await bed.Open.Items.GetAsync(id, Token))!.ReviewOutcome == ReviewOutcome.Rejected)
            {
                rejected.Add(id);
            }
        }

        // Batches of 100: the first is stored, the second rolls back when Stop lands in it.
        Assert.Equal(100, rejected.Count);
        Assert.Equal(rejected.ToHashSet(), entry.ItemIds.ToHashSet());

        await bed.Sender.Send(new UndoReviewActionCommand(), Token);

        foreach (var id in rejected)
        {
            await AssertReviewAsync(null, (await bed.Open.Items.GetAsync(id, Token))!);
            Assert.False((await bed.Open.Metadata.GetAsync(id, Token)).GetActiveRun(AnalyzerKeys.Describer)!.IsRejected);
        }
    }

    // Items with an active, completed run each, added straight to the library.
    private async Task<List<Id<MediaItem>>> SeedAsync(int count)
    {
        var ids = new List<Id<MediaItem>>();
        for (var number = 2; number < count + 2; number++)
        {
            var item = await bed.AddItemAsync(number);
            await ApplyAsync($"Item {number}", null, ["sea", "sand"], item);
            ids.Add(item.Id);
        }

        return ids;
    }

    private sealed class SteadyProgress : IProgress<int>
    {
        private readonly Stopwatch watch = Stopwatch.StartNew();
        private TimeSpan last;

        public int Last { get; private set; }

        public TimeSpan LongestGap { get; private set; }

        public void Report(int value)
        {
            var now = watch.Elapsed;
            LongestGap = now - last > LongestGap ? now - last : LongestGap;
            last = now;
            Last = value;
        }
    }

    private sealed class SynchronousProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }
}
