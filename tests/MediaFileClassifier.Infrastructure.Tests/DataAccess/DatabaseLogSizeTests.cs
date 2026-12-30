#pragma warning disable RS0030 // wall-clock pacing of a benchmark's load and sampling, as WriteConcurrencyTests
using System.Diagnostics;
using System.Globalization;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.Tests.TestSupport;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Sizing;
using MediaFileClassifier.Testing.Timing;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// The size of the database log file (<c>library.db-wal</c>), which the checkpointer empties past a limit (MFC-1236).
/// </summary>
[Collection(TimingTestsCollection.Name)]
public sealed class DatabaseLogSizeTests
{
    private const int SmallLimit = 1024 * 1024;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LogOverTheLimit_IsEmptied_AndNothingIsLost()
    {
        await using var bed = await WriterBed.CreateAsync(SmallLimit);

        await bed.AddPagesAsync(400);

        await TestWait.UntilAsync(() => bed.LogLength == 0, () => $"the log to be emptied; it's {bed.LogLength} bytes");
        await bed.AddPagesAsync(1);
        Assert.Equal(401, await bed.CountPagesAsync());
    }

    [Fact]
    public async Task LogUnderTheLimit_IsKept()
    {
        await using var bed = await WriterBed.CreateAsync(SmallLimit);

        await bed.AddPagesAsync(100);
        await TestWait.UntilAsync(() => bed.Clock.ActiveTimerCount == 1, () => "the checkpointer to wait for the interval");

        Assert.True(bed.LogLength > 0, "The log was emptied under its limit.");
    }

    [Fact]
    public async Task LargeWriteCommittedBeforeTheEmptying_IsCopiedInTheBackgroundFirst()
    {
        await using var bed = await WriterBed.CreateAsync(SmallLimit);
        var gate = new TaskCompletionSource();
        await bed.AddPagesAsync(1);
        await TestWait.UntilAsync(() => bed.Clock.ActiveTimerCount == 1, () => "the checkpointer to wait for the interval");
        await bed.AddPagesAsync(400);

        // The emptying queues behind the blocked write and the large one after it.
        var blocked = bed.Writer.ExecuteWithoutTransactionAsync((_, _) => gate.Task, Token);
        var large = bed.AddPagesAsync(WalCheckpointer.MaxPagesLeft + 500);
        bed.Clock.Advance(WalCheckpointer.Interval);
        gate.SetResult();
        await Task.WhenAll(blocked, large);

        await TestWait.UntilAsync(
            () =>
            {
                bed.Clock.Advance(WalCheckpointer.Interval);
                return bed.LogLength == 0;
            },
            () => $"the log to be emptied; it's {bed.LogLength} bytes");
        Assert.Equal(WalCheckpointer.MaxPagesLeft + 901, await bed.CountPagesAsync());
    }

    [Fact]
    public async Task LogThatAReadHolds_LetsWritesGoOn_AndIsEmptiedAfterTheRead_WithoutAnotherWrite()
    {
        await using var bed = await WriterBed.CreateAsync(SmallLimit);
        await bed.AddPagesAsync(1);
        await using (var connection = await bed.Connections.OpenAsync(Token))
        {
            await using var read = connection.BeginTransaction(deferred: true);
            await using var command = connection.CreateCommand();
            command.Transaction = read;
            command.CommandText = "SELECT COUNT(*) FROM pages;";
            Assert.Equal(1L, await command.ExecuteScalarAsync(Token));

            await bed.AddPagesAsync(400);
            await bed.AdvanceAsync(WalCheckpointer.Interval);
            await bed.AddPagesAsync(1);

            Assert.True(bed.LogLength > SmallLimit, "The log was emptied under a read.");
            Assert.Equal(1L, await command.ExecuteScalarAsync(Token));
        }

        await TestWait.UntilAsync(
            () =>
            {
                bed.Clock.Advance(WalCheckpointer.Interval);
                return bed.LogLength == 0;
            },
            () => $"the log to be emptied after the read; it's {bed.LogLength} bytes");
        Assert.Equal(402, await bed.CountPagesAsync());
    }

    /// <summary>
    /// Bulk edits in a row, without and with readers. <c>MFC_LOG_SIZE_BENCHMARK_ITEMS</c> sets the number of items, e.g.
    /// 100000; that takes over 7 minutes, so add <c>-p:MfcHangDumpTimeout=30m</c>. The sizes and times are in the
    /// test output. Before MFC-1236 the log passed 3 GB with 100,000 items and 450 MB with 15,000.
    /// </summary>
    [Large]
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task BulkEditsInARow_KeepTheLogSmall(int readerCount)
    {
        var count = Environment.GetEnvironmentVariable("MFC_LOG_SIZE_BENCHMARK_ITEMS") is { Length: > 0 } text
            ? int.Parse(text, CultureInfo.InvariantCulture)
            : 8_000;
        await using var bed = await LibraryTestBed.CreateAsync();
        bed.ChecksHistory = false; // Checking the history of every item would take longer than the edits.
        var log = new FileInfo(bed.Library.Layout.DatabasePath + "-wal");
        var peak = 0L;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var sampler = Task.Run(SampleAsync, Token);
        var items = Enumerable.Range(1, count).Select(bed.NewItem).ToList();
        await bed.Library.Items.AddRangeAsync(items, Token);
        var ids = items.Select(item => item.Id).ToList();

        var readers = Enumerable.Range(0, readerCount).Select(seed => Task.Run(() => ReadAsync(seed), Token)).ToList();
        var edits = new List<TimeSpan>();
        var editor = Task.Run(EditAsync, Token);
        for (var round = 1; round <= 3; round++)
        {
            var watch = Stopwatch.StartNew();
            await bed.Library.Metadata.AddTagAsync(ids, new MetadataOperation(MetadataOperationKind.BulkEdit), TagName.From($"trip {round}"), Token);
            Write($"tag {round}: {watch.Elapsed.TotalSeconds:0.0} s, largest log so far {Interlocked.Read(ref peak) / 1048576.0:0} MB");
        }

        await stop.CancelAsync();
        await Task.WhenAll([sampler, editor, .. readers]);
        edits.Sort();
        Write($"edits: n={edits.Count} p50={edits[edits.Count / 2].TotalMilliseconds:0} max={edits[^1].TotalMilliseconds:0} ms");

        // The writes that commit while the log is about to be emptied take it a little over the limit.
        // Slow reads can hold it up for longer on a busy machine.
        if (readerCount == 0 || TestPerformance.Enabled)
        {
            Assert.InRange(peak, 1, WalCheckpointer.LogSizeLimit * 3 / 2);
        }

        void Write(FormattableString line) =>
            TestContext.Current.TestOutputHelper?.WriteLine($"readers {readerCount}, {line.ToString(CultureInfo.InvariantCulture)}");

        async Task SampleAsync()
        {
            while (!stop.IsCancellationRequested)
            {
                log.Refresh();
                Interlocked.Exchange(ref peak, Math.Max(peak, log.Exists ? log.Length : 0));
                await Task.Delay(50, Token);
            }
        }

        async Task ReadAsync(int seed)
        {
            var random = new Random(seed);
            while (!stop.IsCancellationRequested)
            {
                await bed.Library.Items.GetPageAsync(random.Next(count), 100, Token);
                await Task.Delay(5, Token);
            }
        }

        async Task EditAsync()
        {
            var item = items[0];
            while (!stop.IsCancellationRequested)
            {
                item.SetFavorite(!item.IsFavorite, DateTimeOffset.UtcNow);
                var watch = Stopwatch.StartNew();
                await bed.Library.Items.UpdateAsync(item, Token);
                edits.Add(watch.Elapsed);
                await Task.Delay(100, Token);
            }
        }
    }

    // A writer on its own database, so no other checkpointer touches the log.
    private sealed class WriterBed : IAsyncDisposable
    {
        private readonly TemporaryFolder folder = new();

        private WriterBed() => Connections = new LibraryConnectionFactory(Path.Combine(folder.Path, "library.db"));

        public LibraryConnectionFactory Connections { get; }

        public LibraryWriter Writer { get; private set; } = null!;

        public ManualClock Clock { get; } = new();

        public long LogLength => new FileInfo(Path.Combine(folder.Path, "library.db-wal")).Length;

        public static async Task<WriterBed> CreateAsync(long logSizeLimit)
        {
            var bed = new WriterBed();
            bed.Writer = await LibraryWriter.StartAsync(bed.Connections, bed.Clock, logSizeLimit, Token);
            return bed;
        }

        // Each page row fills a little more than one page of 4 KB.
        public Task AddPagesAsync(int count) => Writer.ExecuteWithoutTransactionAsync(
            async (connection, token) =>
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE IF NOT EXISTS pages (data BLOB); WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < $count) INSERT INTO pages SELECT randomblob(4096) FROM n;";
                command.Parameters.AddWithValue("$count", count);
                await command.ExecuteNonQueryAsync(token);
            },
            Token);

        public async Task<long> CountPagesAsync()
        {
            await using var connection = await Connections.OpenAsync(Token);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM pages;";
            return (long)(await command.ExecuteScalarAsync(Token))!;
        }

        // Waits until the checkpointer is done and waits out its interval, then lets the time pass.
        public async Task AdvanceAsync(TimeSpan time)
        {
            await TestWait.UntilAsync(() => Clock.ActiveTimerCount == 1, () => "the checkpointer to wait for the interval");
            Clock.Advance(time);
            await TestWait.UntilAsync(() => Clock.ActiveTimerCount == 1, () => "the checkpointer to wait for the next interval");
        }

        // Closes the pooled connections too, so the folder can be deleted.
        public async ValueTask DisposeAsync()
        {
            await Writer.DisposeAsync();
            Connections.Close();
            folder.Dispose();
        }
    }
}
