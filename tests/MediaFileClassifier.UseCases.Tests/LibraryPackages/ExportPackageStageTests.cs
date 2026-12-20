using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ExportPackage;
using MediaFileClassifier.UseCases.Tests.Analysis;
using MediaFileClassifier.UseCases.Tests.Libraries;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.UseCases.Tests.LibraryPackages;

public sealed class ExportPackageStageTests : IAsyncDisposable
{
    private readonly TemporaryFolder folder = new();
    private readonly FakeOpenLibrary library;
    private readonly ScriptedWriter writer = new();
    private readonly PackageExports exports = new();

    public ExportPackageStageTests()
    {
        library = new FakeOpenLibrary(LibraryLayout.For(folder.Path, "test"), "test") { PackageWriterService = writer };
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Handle_KnownRequest_WritesThePackageAndRecordsTheOutcome()
    {
        var request = new PackageExportRequest(new LibraryPackageOptions(PackageScope.Library, PackageEmbeddings.None), folder.Combine("a.mfcpkg"));
        var id = exports.Register(request);
        var progress = new List<LibraryPackageProgress>();
        exports.Changed += (_, _) =>
        {
            if (exports.Progress is { } current)
            {
                progress.Add(current);
            }
        };

        await CreateStage().HandleAsync(Context(id.ToString()), Token);

        var call = Assert.Single(writer.Calls);
        Assert.Equal(request, call);
        Assert.Equal([new LibraryPackageProgress(1, 2), new LibraryPackageProgress(2, 2)], progress);
        Assert.True(exports.LastOutcome!.Succeeded);
        Assert.Equal(writer.Result, exports.LastOutcome.Result);
        Assert.Null(exports.Progress);
        Assert.Null(exports.Find(id));
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("0193d5c4-0000-7000-8000-000000000000")]
    public async Task Handle_RequestFromAnEarlierRun_FailsAsInterruptedWithoutWriting(string payload)
    {
        var failure = await Assert.ThrowsAsync<PackageExportException>(() => CreateStage().HandleAsync(Context(payload), Token));

        Assert.Contains("interrupted", failure.Message, StringComparison.Ordinal);
        Assert.Empty(writer.Calls);
    }

    [Fact]
    public async Task Handle_WriterFails_FailsForGoodAndRecordsTheError()
    {
        writer.Failure = new IOException("The disk is full.");
        var id = exports.Register(new PackageExportRequest(LibraryPackageOptions.Default, folder.Combine("a.mfcpkg")));

        var failure = await Assert.ThrowsAsync<PackageExportException>(() => CreateStage().HandleAsync(Context(id.ToString()), Token));

        // No inner IOException, which the job system would classify as transient and retry.
        Assert.Null(failure.InnerException);
        Assert.Contains("The disk is full.", failure.Message, StringComparison.Ordinal);
        Assert.False(exports.LastOutcome!.Succeeded);
        Assert.Equal("The disk is full.", exports.LastOutcome.Error);
    }

    [Fact]
    public async Task Handle_Cancelled_KeepsTheRequestSoAResumedJobRunsAgain()
    {
        using var cancel = new CancellationTokenSource();
        writer.OnWrite = cancel.Cancel;
        var id = exports.Register(new PackageExportRequest(LibraryPackageOptions.Default, folder.Combine("a.mfcpkg")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateStage().HandleAsync(Context(id.ToString()), cancel.Token));

        Assert.NotNull(exports.Find(id));
        Assert.Null(exports.LastOutcome);
    }

    public async ValueTask DisposeAsync()
    {
        await library.DisposeAsync();
        folder.Dispose();
    }

    private ExportPackageStage CreateStage() => new(exports, NullLogger<ExportPackageStage>.Instance);

    private WorkItemContext Context(string payload) =>
        new(
            WorkItem.Create(Id<ProcessingJob>.New(), null, PackageExportJobs.Stage, ResourcePool.Io, (int)JobPriority.UserAction, payload, DateTimeOffset.UnixEpoch),
            new RecordingScheduler { OpenLibrary = library });

    private sealed class ScriptedWriter : ILibraryPackageWriter
    {
        public List<PackageExportRequest> Calls { get; } = [];

        public LibraryPackageResult Result { get; } = new(Guid.NewGuid(), 2, Array.Empty<Id<ModelRegistration>>(), 1234);

        public Exception? Failure { get; set; }

        public Action? OnWrite { get; set; }

        public Task<LibraryPackageResult> WriteAsync(
            LibraryPackageOptions options,
            string destinationPath,
            IProgress<LibraryPackageProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Calls.Add(new PackageExportRequest(options, destinationPath));
            OnWrite?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            if (Failure is not null)
            {
                throw Failure;
            }

            progress?.Report(new LibraryPackageProgress(1, 2));
            progress?.Report(new LibraryPackageProgress(2, 2));
            return Task.FromResult(Result);
        }
    }
}
