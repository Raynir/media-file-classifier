using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;
using MediaFileClassifier.UseCases.Tests.Analysis;
using MediaFileClassifier.UseCases.Tests.Libraries;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.UseCases.Tests.LibraryPackages;

public sealed class ImportPackageCommandHandlerTests : IAsyncDisposable
{
    private readonly TemporaryFolder folder = new();
    private readonly FakeOpenLibrary library;
    private readonly RecordingScheduler scheduler;
    private readonly PackageImports imports = new();
    private readonly StubReader reader = new();

    public ImportPackageCommandHandlerTests()
    {
        library = new FakeOpenLibrary(LibraryLayout.For(folder.Path, "test"), "test");
        library.ItemList.Items.Add(MediaItem.Discover(
            Id<IndexedFolder>.New(), RelativePath.From("a.jpg"), MediaType.Image, 1, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, DateTimeOffset.UnixEpoch));
        scheduler = new RecordingScheduler { OpenLibrary = library };
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string PackagePath => folder.Combine("import" + LibraryPackageFormat.Extension);

    [Fact]
    public async Task Handle_ReadablePackage_QueuesOneWorkItemThatFindsTheRequest()
    {
        var result = await HandleAsync();

        Assert.Equal(ImportPackageOutcome.Started, result.Outcome);
        Assert.NotNull(result.JobId);
        var request = Assert.Single(scheduler.Requests);
        Assert.Equal(PackageImportJobs.Job, request.Type);
        Assert.Equal(JobPriority.UserAction, request.Priority);
        var workItem = Assert.Single(request.WorkItems);
        Assert.Equal(PackageImportJobs.Stage, workItem.Stage);
        Assert.Equal(PackagePath, imports.Find(Guid.Parse(workItem.Payload!)));
        Assert.True(reader.Package.IsDisposed);
    }

    [Fact]
    public async Task Handle_ImportOfAnotherLibraryWaiting_KeepsItsRequest()
    {
        var waiting = imports.Register("other.mfcpkg");

        await HandleAsync();

        Assert.Equal("other.mfcpkg", imports.Find(waiting));
    }

    [Fact]
    public async Task Handle_ImportUnfinished_IsBusyAndQueuesNothing()
    {
        library.JobList.Unfinished.Add(new ProcessingJob
        {
            Id = Id<ProcessingJob>.New(),
            Type = PackageImportJobs.Job,
            Description = "Import metadata",
            CreatedAt = DateTimeOffset.UnixEpoch,
        });

        await AssertRefusedAsync(ImportPackageOutcome.Busy);
    }

    [Fact]
    public async Task Handle_LibraryWithoutItems_IsRefused()
    {
        library.ItemList.Items.Clear();

        await AssertRefusedAsync(ImportPackageOutcome.EmptyLibrary);
    }

    [Fact]
    public async Task Handle_PackageTheReaderRefuses_IsRefusedWithTheReason()
    {
        reader.Refusal = new LibraryPackageProblem(LibraryPackageProblemKind.NewerFormat, "Format 9.0.");

        var result = await AssertRefusedAsync(ImportPackageOutcome.PackageRefused);

        Assert.Equal(reader.Refusal, result.Refusal);
    }

    [Fact]
    public async Task Handle_NoLibraryOpen_IsUnavailable()
    {
        var handler = new ImportPackageCommandHandler(imports, reader, NullLogger<ImportPackageCommandHandler>.Instance, new FakeJobSystem(null));

        var result = await handler.Handle(new ImportPackageCommand(PackagePath), Token);

        Assert.Equal(ImportPackageOutcome.Unavailable, result.Outcome);
    }

    public async ValueTask DisposeAsync()
    {
        await library.DisposeAsync();
        folder.Dispose();
    }

    private Task<ImportPackageResult> HandleAsync() =>
        new ImportPackageCommandHandler(imports, reader, NullLogger<ImportPackageCommandHandler>.Instance, new FakeJobSystem(scheduler))
            .Handle(new ImportPackageCommand(PackagePath), Token);

    private async Task<ImportPackageResult> AssertRefusedAsync(ImportPackageOutcome outcome)
    {
        var result = await HandleAsync();

        Assert.Equal(outcome, result.Outcome);
        Assert.Null(result.JobId);
        Assert.Empty(scheduler.Requests);
        return result;
    }

    private sealed class StubReader : ILibraryPackageReader
    {
        public Task<IReadOnlyDictionary<Guid, PackageItemDetails>?> ReadItemDetailsAsync(string packagePath, PackageImport import, IReadOnlyCollection<Guid> packageItemIds, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public LibraryPackageProblem? Refusal { get; set; }

        public StubPackage Package { get; } = new();

        public Task<LibraryPackageOpenResult> OpenAsync(string packagePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(Refusal is { } refusal
                ? LibraryPackageOpenResult.Refused(new LibraryPackageValidation(null, [refusal]))
                : LibraryPackageOpenResult.Opened(Package));
    }

    private sealed class StubPackage : IOpenedLibraryPackage
    {
        public bool IsDisposed { get; private set; }

        public string OriginalPath => throw new NotSupportedException();

        public string ReadPath => throw new NotSupportedException();

        public LibraryPackageManifest Manifest { get; } = new(
            new PackageFormatVersion(1, 0), Guid.NewGuid(), DateTimeOffset.UnixEpoch, "1.8.0", "Windows", Guid.NewGuid(), 31, PackageScope.Library, [], 1, new Dictionary<string, string>());

        public LibraryPackageValidation Validation => new(Manifest, []);

        public PackageFormatVersion SourceFormat => Manifest.FormatVersion;

        public bool WasUpgraded => false;

        public bool IsNewerMinor => false;

        public Task<LibraryPackageSummary> ReadSummaryAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<PackageFolder>> ReadFoldersAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<PackageItem> ReadItemsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask DisposeAsync()
        {
            IsDisposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
