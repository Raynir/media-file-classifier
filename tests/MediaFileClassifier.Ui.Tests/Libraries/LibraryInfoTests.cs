#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Libraries;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Libraries.Statistics;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.ViewModels.Libraries;
using MediaFileClassifier.Ui.Views.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.Duplicates.GetDuplicateStatistics;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediaFileClassifier.UseCases.Libraries.GetLibraryDiskUsage;
using MediaFileClassifier.UseCases.Libraries.GetLibraryStatistics;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Libraries;

/// <summary>
/// The library information view and its live statistics (E02-S05-T02), with real library storage.
/// </summary>
public sealed class LibraryInfoTests : IAsyncDisposable
{
    private readonly TestServices app = TestServices.Build();
    private readonly ManualClock clock = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IOpenLibrary Library => app.Services.GetRequiredService<ILibrarySession>().Current!;

    [Fact]
    public async Task Monitor_CountsTheOpenLibrary_AndCountsAgainOnceAfterABurstOfChanges()
    {
        var folder = await CreateLibraryAsync();
        using var monitor = NewMonitor(out var sender);
        monitor.Start();
        await TestWait.UntilAsync(() => monitor.Current is not null, () => "monitor.Current is not null");
        Assert.Equal(new LibraryStatistics(2, 0, 1, 1, 2, 0, 0, 200, 0, 100), monitor.Current);
        var queries = sender.Count;

        // An import writes in batches; the counts wait for the interval, then cover all of them in one query.
        await Library.Items.AddAsync(Item(folder, "c.jpg", MediaType.Image), Token);
        await Library.Items.AddAsync(Item(folder, "d.mp4", MediaType.Video), Token);
        Assert.Equal(3, monitor.Current!.Total);
        clock.Advance(LibraryStatisticsMonitor.RefreshInterval);
        await TestWait.UntilAsync(() => monitor.Current!.Total == 5, () => "monitor.Current!.Total == 5");

        Assert.Equal(queries + 1, sender.Count);
        Assert.Equal(new LibraryStatistics(3, 0, 2, 1, 4, 0, 0, 300, 0, 200), monitor.Current);
    }

    [Fact]
    public async Task Monitor_ForgetsTheStatistics_WhenTheLibraryCloses()
    {
        await CreateLibraryAsync();
        using var monitor = NewMonitor(out _);
        monitor.Start();
        await TestWait.UntilAsync(() => monitor.Current is not null, () => "monitor.Current is not null");
        var changes = 0;
        monitor.Changed += (_, _) => changes++;

        await app.Services.GetRequiredService<ILibrarySession>().SetCurrentAsync(null);
        await TestWait.UntilAsync(() => monitor.Current is null, () => "monitor.Current is null");

        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task Monitor_ReportsAChange_WhenAnotherLibraryWithTheSameCountsOpens()
    {
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("First", app.Root), Token);
        using var monitor = NewMonitor(out _);
        monitor.Start();
        await TestWait.UntilAsync(() => monitor.Current is not null, () => "monitor.Current is not null");
        var changes = 0;
        monitor.Changed += (_, _) => changes++;

        // Both libraries are empty, so the counts are equal; views still need to know to reload.
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Second", Path.Combine(app.Root, "second")), Token);
        await TestWait.UntilAsync(() => changes > 0, () => "changes > 0");
    }

    [Fact]
    public async Task Monitor_GetsTheOpenLibrarysStatistics_WithOneCountForEveryCaller()
    {
        await CreateLibraryAsync();
        using var monitor = NewMonitor(out var sender);
        monitor.Start();

        var answers = await Task.WhenAll(monitor.GetCurrentAsync(), monitor.GetCurrentAsync());

        Assert.All(answers, answer => Assert.Equal(3, answer?.Total));
        Assert.Equal(1, sender.Count);

        // Another library: never the previous one's figures.
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Second", Path.Combine(app.Root, "second")), Token);
        Assert.Equal(0, (await monitor.GetCurrentAsync())?.Total);
    }

    [Fact]
    public async Task Monitor_GetsNothing_WhenTheStatisticsCantBeRead_AndCountsAgainWhenAskedAgain()
    {
        await CreateLibraryAsync();
        using var monitor = NewMonitor(out var sender);
        sender.Fails = true;
        monitor.Start();

        Assert.Null(await monitor.GetCurrentAsync());

        sender.Fails = false;
        Assert.Equal(3, (await monitor.GetCurrentAsync())?.Total);
    }

    [Fact]
    public async Task ViewModel_ShowsTheOpenDuplicateGroups_AndFollowsThemAsTheyChange()
    {
        var folder = await CreateLibraryAsync();
        using var monitor = NewMonitor(out _);
        using var viewModel = new LibraryInfoViewModel(monitor, app.Services.GetRequiredService<ILibrarySession>(), TestLocalizer.EnUs(), app.Services.GetRequiredService<ISender>(), clock, action => action());
        viewModel.Attach();
        await TestWait.UntilAsync(() => viewModel.HasLibrary, () => "viewModel.HasLibrary");
        var rows = viewModel.Groups[2].Rows;
        Assert.Equal(["Open duplicate groups: 0", $"Wasted space: {Format.FileSize(0)}"], rows.Select(row => row.AccessibleName));

        // Two copies of 100 bytes form a group: one copy is wasted. Reconciling raises the repository's Changed event.
        var copies = new[] { Item(folder, "copy1.jpg", MediaType.Image), Item(folder, "copy2.jpg", MediaType.Image) };
        foreach (var copy in copies)
        {
            copy.SetHashes(copy.Hashes with { ContentHash = 42 });
        }

        await Library.Items.AddRangeAsync(copies, Token);
        while (await Library.Duplicates.ReconcileAsync(100, DateTimeOffset.UtcNow, Token) is { Hashes: > 0 })
        {
        }

        clock.Advance(LibraryStatisticsMonitor.RefreshInterval);
        await TestWait.UntilAsync(() => rows[0].Value == "1", () => "rows[0].Value == \"1\"");

        Assert.Equal(Format.FileSize(100), rows[1].Value);
    }

    [Fact]
    public async Task ViewModel_ShowsTheGroupsAndRows_AndRefreshesWhileItemsAreImported()
    {
        var folder = await CreateLibraryAsync();
        using var monitor = NewMonitor(out _);
        using var viewModel = new LibraryInfoViewModel(monitor, app.Services.GetRequiredService<ILibrarySession>(), TestLocalizer.EnUs(), app.Services.GetRequiredService<ISender>(), clock, action => action());
        Assert.False(viewModel.HasLibrary);

        viewModel.Attach();
        await TestWait.UntilAsync(() => viewModel.HasLibrary, () => "viewModel.HasLibrary");

        Assert.Equal("Family", viewModel.LibraryName);
        Assert.Equal(["Items", "Status", "Duplicates", "Disk usage"], viewModel.Groups.Select(group => group.Header));
        Assert.Equal(
            ["Total: 3", "Images: 2", "Animated images: 0", "Videos: 1", "Indexed: 1", "Pending: 2", "Errors: 0", "Missing: 0", "Open duplicate groups: 0", $"Wasted space: {Format.FileSize(0)}", $"Media files: {Format.FileSize(300)}"],
            viewModel.Groups.SelectMany(group => group.Rows).Take(11).Select(row => row.AccessibleName));

        // The disk usage is measured in the background. The database's size can't be compared with a second measurement: SQLite
        // grows and checkpoints its write-ahead log on its own, so two measurements a moment apart differ (MFC-1085). The meter's
        // own sums are tested in LibraryDiskUsageMeterTests; here the rows only have to show the database and the folders.
        var disk = viewModel.Groups[3].Rows;
        await TestWait.UntilAsync(() => disk[1].Value != "Calculating…", () => "disk[1].Value != \"Calculating…\"");
        var actual = LibraryDiskUsageMeter.Measure(Library.Layout);
        Assert.NotEqual(Format.FileSize(0), disk[1].Value);
        Assert.Equal([Format.FileSize(actual.ThumbnailsBytes), Format.FileSize(actual.BackupsBytes)], disk.Skip(2).Take(2).Select(row => row.Value));
        Assert.NotEqual(Format.FileSize(0), disk[^1].Value);

        await Library.Items.AddAsync(Item(folder, "e.jpg", MediaType.Image), Token);
        clock.Advance(LibraryStatisticsMonitor.RefreshInterval);
        await TestWait.UntilAsync(() => viewModel.Groups[0].Rows[0].Value == "4", () => "viewModel.Groups[0].Rows[0].Value == \"4\"");

        // Hidden, it stops following: a later change leaves the rows as they were.
        viewModel.Detach();
        await Library.Items.AddAsync(Item(folder, "f.jpg", MediaType.Image), Token);
        clock.Advance(LibraryStatisticsMonitor.RefreshInterval);
        await TestWait.UntilAsync(() => monitor.Current!.Total == 5, () => "monitor.Current!.Total == 5");
        Assert.Equal("4", viewModel.Groups[0].Rows[0].Value);
    }

    [Fact]
    public async Task GetCurrent_WhileThePreviousLibraryIsCounted_CountsTheNewOne()
    {
        await CreateLibraryAsync();
        var sender = new HeldStatisticsSender(app.Services.GetRequiredService<ISender>());

        // The change of the library isn't handled on the UI thread yet.
        using var monitor = new LibraryStatisticsMonitor(sender, app.Services.GetRequiredService<ILibrarySession>(), clock, _ => { });
        monitor.Start();
        await sender.Counted.Task.WaitAsync(TestWait.Scale(TestWait.DefaultTimeout), Token);
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Work", app.Root), Token);

        var current = monitor.GetCurrentAsync();
        sender.Release.SetResult();

        Assert.Equal(0, (await current)?.Total);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ViewModel_SaysThatTheMediaSizeIncludesPairedRawFiles_OnlyWhenItDoes(bool includes)
    {
        await CreateLibraryAsync();
        var sender = new PairedStatisticsSender(includes);
        using var monitor = new LibraryStatisticsMonitor(sender, app.Services.GetRequiredService<ILibrarySession>(), clock, action => action());
        using var viewModel = new LibraryInfoViewModel(monitor, app.Services.GetRequiredService<ILibrarySession>(), TestLocalizer.EnUs(), sender, clock, action => action());

        viewModel.Attach();
        await TestWait.UntilAsync(() => viewModel.HasLibrary, () => "viewModel.HasLibrary");

        var mediaFiles = viewModel.Groups[3].Rows[0];
        Assert.Equal(includes ? "Includes paired RAW files." : null, mediaFiles.Note);
    }

    [Fact]
    public Task Window_ShowsTheRows_AndCloseClosesIt() => TestApp.RunAsync(() =>
    {
        var sender = new StatisticsSender();
        var session = new FakeBrowserSession();
        var monitor = new LibraryStatisticsMonitor(sender, session, clock, action => action());
        using var viewModel = new LibraryInfoViewModel(monitor, session, Localizer.Current, sender, clock, action => action());
        viewModel.Attach();
        Dispatcher.UIThread.RunJobs();

        // Disk usage loading: the item rows show at once, the disk rows say so until the sizes are in.
        var disk = viewModel.Groups[3].Rows;
        Assert.All(disk.Skip(1), row => Assert.Equal(Localizer.Current.Get("LibraryInfo_Calculating"), row.Value));
        sender.Disk.SetResult(new LibraryDiskUsage(1024, 2048, 0));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Format.FileSize(3072), disk[^1].Value);

        // Every 30 seconds while shown, it's measured again (the cache answers when it's younger).
        clock.Advance(LibraryInfoViewModel.DiskUsageInterval);
        Assert.Equal(2, sender.DiskQueries);
        var window = new LibraryInfoWindow { DataContext = viewModel };
        var closed = false;
        window.Closed += (_, _) => closed = true;

        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.True(viewModel.HasLibrary);
        var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text).ToList();
        Assert.True(texts.Contains("Animated images"), string.Join("|", texts));
        Assert.Contains(Format.Number(12_345), texts);
        Assert.Contains("Open duplicate groups", texts);
        Assert.Contains(Format.Number(128), texts);
        Assert.Contains(Format.FileSize(14_200_000_000), texts);
        var close = window.FindControl<Button>("CloseButton")!;
        Assert.True(close.IsCancel);
        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.True(closed);
        monitor.Dispose();
    });

    public async ValueTask DisposeAsync() => await app.DisposeAsync();

    private static MediaItem Item(IndexedFolder folder, string path, MediaType type)
    {
        var now = DateTimeOffset.UtcNow;
        return MediaItem.Discover(folder.Id, RelativePath.From(path), type, 100, now, now, null, now);
    }

    private LibraryStatisticsMonitor NewMonitor(out CountingSender sender)
    {
        sender = new CountingSender(app.Services.GetRequiredService<ISender>());
        return new LibraryStatisticsMonitor(sender, app.Services.GetRequiredService<ILibrarySession>(), clock, action => action());
    }

    // Two images (one indexed) and a video, plus an excluded image that doesn't count.
    private async Task<IndexedFolder> CreateLibraryAsync()
    {
        await app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Family", app.Root), Token);
        var folder = IndexedFolder.Create(Library.Library.Id, Path.Combine(app.Root, "photos"), Path.Combine(app.Root, "photos"), DateTimeOffset.UtcNow);
        await Library.Folders.AddAsync(folder, Token);
        var indexed = Item(folder, "a.jpg", MediaType.Image);
        indexed.ChangeStatus(MediaItemStatus.Pending, DateTimeOffset.UtcNow);
        indexed.ChangeStatus(MediaItemStatus.Indexed, DateTimeOffset.UtcNow);
        var excluded = Item(folder, "x.jpg", MediaType.Image);
        excluded.ChangeStatus(MediaItemStatus.Excluded, DateTimeOffset.UtcNow);
        await Library.Items.AddRangeAsync([indexed, Item(folder, "b.jpg", MediaType.Image), Item(folder, "v.mp4", MediaType.Video), excluded], Token);
        return folder;
    }

    private sealed class PairedStatisticsSender(bool includes) : FakeSender
    {
        protected override object? Handle(object request) => request switch
        {
            GetLibraryStatisticsQuery => new LibraryStatistics(1, 0, 0, 1, 0, 0, 0, 100, 0, 0, includes),
            GetDuplicateStatisticsQuery => new DuplicateStatistics(0, 0),
            GetLibraryDiskUsageQuery => null,
            _ => throw new NotSupportedException(request.GetType().Name),
        };
    }

    /// <summary>
    /// Passes requests on and holds the answer of the first statistics query.
    /// </summary>
    private sealed class HeldStatisticsSender(ISender inner) : FakeSender
    {
        private int queries;

        public TaskCompletionSource Counted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            var answer = await inner.Send(request, cancellationToken);
            if (request is GetLibraryStatisticsQuery && Interlocked.Increment(ref queries) == 1)
            {
                Counted.SetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }

            return answer;
        }
    }

    /// <summary>
    /// Passes requests on and counts the statistics queries.
    /// </summary>
    private sealed class CountingSender(ISender inner) : FakeSender
    {
        public int Count { get; private set; }

        public bool Fails { get; set; }

        public override Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is GetLibraryStatisticsQuery)
            {
                Count++;
                if (Fails)
                {
                    return Task.FromException<TResponse>(new InvalidOperationException("The library can't be read."));
                }
            }

            return inner.Send(request, cancellationToken);
        }
    }

    /// <summary>
    /// Answers fixed statistics.
    /// </summary>
    private sealed class StatisticsSender : FakeSender
    {
        public TaskCompletionSource<LibraryDiskUsage?> Disk { get; } = new();

        public int DiskQueries { get; private set; }

        public override Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is GetLibraryDiskUsageQuery)
            {
                DiskQueries++;
                return (Task<TResponse>)(object)Disk.Task;
            }

            return base.Send(request, cancellationToken);
        }

        protected override object? Handle(object request) => request switch
        {
            GetLibraryStatisticsQuery => new LibraryStatistics(12_000, 345, 0, 12_345, 0, 0, 0, 900_000, 100_000, 0),
            GetDuplicateStatisticsQuery => new DuplicateStatistics(128, 14_200_000_000),
            _ => throw new NotSupportedException(),
        };
    }
}
