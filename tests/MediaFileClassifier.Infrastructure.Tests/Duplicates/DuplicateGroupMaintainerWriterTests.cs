using MediaFileClassifier.Domain.Embeddings;
using MediaFileClassifier.Infrastructure.Tests.Search;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Duplicates;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Infrastructure.Tests.Duplicates;

/// <summary>
/// <see cref="DuplicateGroupMaintainer"/> on a real library writer (MFC-1155): a run that a change event starts on the
/// writer's thread must not count as a write nested in that write (D072).
/// </summary>
public sealed class DuplicateGroupMaintainerWriterTests : IAsyncLifetime
{
    private static readonly IReadOnlyList<NearDuplicateFeature> Features = NearDuplicateFeature.Load();

    private readonly RecordingLogger logger = new();
    private VisualDuplicateTestBed bed = null!;
    private DuplicateGroupMaintainer maintainer = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        bed = await VisualDuplicateTestBed.CreateAsync();
        maintainer = new DuplicateGroupMaintainer(
            new TestSession(bed.Library.Library),
            bed.Library.Clock,
            logger,
            bed.Detector,
            bed.Index,
            delay: TimeSpan.Zero);
    }

    public async ValueTask DisposeAsync()
    {
        maintainer.Dispose();
        await bed.DisposeAsync();
    }

    [Fact]
    public async Task EmbeddingsWritten_WhileIdle_ReconcilesWithoutWaitingForTheWrite()
    {
        maintainer.Start();
        await bed.AddAsync(Features.Where(feature => feature.MediaType == "Image").Take(2));
        await maintainer.IdleAsync();
        var item = bed.Items.Values.First();

        // The embeddings' Changed event is raised on the writer right after the commit, so the run it starts begins
        // there, while the maintainer is idle.
        await bed.Library.Library.Embeddings.ReplaceAsync(
            item.Id,
            bed.Model.Id,
            [Embedding.Create(item.Id, bed.Model, EmbeddingKind.Image, Features[0].DecodeVector(), bed.Library.Clock.Tick())],
            Token);

        // The event starts the run before the write's caller resumes, so this waits for it.
        await maintainer.IdleAsync();

        Assert.Empty(logger.Failures);

        // The run checks the item for visual duplicates too, once the vector index is ready.
        await TestWait.UntilAsync(
            token => bed.Library.Library.VisualDuplicates.CountQueuedAsync(token),
            queued => queued == 0,
            queued => $"the visual queue to be empty; it has {queued}");
        Assert.Empty(logger.Failures);
    }

    private sealed class RecordingLogger : ILogger<DuplicateGroupMaintainer>
    {
        public List<Exception> Failures { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not null)
            {
                lock (Failures)
                {
                    Failures.Add(exception);
                }
            }
        }
    }
}
