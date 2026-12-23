using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ExportPackage;
using MediaFileClassifier.UseCases.Tests.Analysis;
using MediaFileClassifier.UseCases.Tests.Libraries;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.UseCases.Tests.LibraryPackages;

public sealed class ExportPackageCommandHandlerTests : IAsyncDisposable
{
    private readonly TemporaryFolder folder = new();
    private readonly FakeOpenLibrary library;
    private readonly RecordingScheduler scheduler;
    private readonly PackageExports exports = new();

    public ExportPackageCommandHandlerTests()
    {
        library = new FakeOpenLibrary(LibraryLayout.For(folder.Path, "test"), "test");
        scheduler = new RecordingScheduler { OpenLibrary = library };
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Destination => folder.Combine("export" + LibraryPackageFormat.Extension);

    [Fact]
    public async Task Handle_WholeLibrary_QueuesOneWorkItemThatFindsTheRequest()
    {
        var options = new LibraryPackageOptions(PackageScope.Library, PackageEmbeddings.AllModels);

        var result = await CreateHandler().Handle(new ExportPackageCommand(options, Destination), Token);

        Assert.Equal(ExportPackageOutcome.Started, result.Outcome);
        Assert.NotNull(result.JobId);
        var request = Assert.Single(scheduler.Requests);
        Assert.Equal(PackageExportJobs.Job, request.Type);
        Assert.Equal(JobPriority.UserAction, request.Priority);
        var workItem = Assert.Single(request.WorkItems);
        Assert.Equal(PackageExportJobs.Stage, workItem.Stage);
        Assert.Null(workItem.ItemId);
        var stored = exports.Find(Guid.Parse(workItem.Payload!));
        Assert.Equal(new PackageExportRequest(options, Destination), stored);
    }

    [Fact]
    public async Task Handle_ExportUnfinished_IsBusyAndQueuesNothing()
    {
        library.JobList.Unfinished.Add(new ProcessingJob
        {
            Id = Id<ProcessingJob>.New(),
            Type = PackageExportJobs.Job,
            Description = "Export metadata",
            CreatedAt = DateTimeOffset.UnixEpoch,
        });

        var result = await CreateHandler().Handle(new ExportPackageCommand(LibraryPackageOptions.Default, Destination), Token);

        Assert.Equal(ExportPackageOutcome.Busy, result.Outcome);
        Assert.Empty(scheduler.Requests);
    }

    [Fact]
    public async Task Handle_NoJobSystem_IsUnavailable()
    {
        var handler = new ExportPackageCommandHandler(exports, NullLogger<ExportPackageCommandHandler>.Instance, new FakeJobSystem(null));

        var result = await handler.Handle(new ExportPackageCommand(LibraryPackageOptions.Default, Destination), Token);

        Assert.Equal(ExportPackageOutcome.Unavailable, result.Outcome);
    }

    [Fact]
    public async Task Handle_DestinationFolderMissing_QueuesNothing()
    {
        var destination = folder.Combine("missing", "export" + LibraryPackageFormat.Extension);

        var result = await CreateHandler().Handle(new ExportPackageCommand(LibraryPackageOptions.Default, destination), Token);

        Assert.Equal(ExportPackageOutcome.DestinationFolderMissing, result.Outcome);
        Assert.Empty(scheduler.Requests);
    }

    [Theory]
    [InlineData(PackageScope.Folders)]
    [InlineData(PackageScope.Selection)]
    public async Task Handle_PartialScopeWithNothingChosen_QueuesNothing(PackageScope scope)
    {
        var options = new LibraryPackageOptions(scope, FolderIds: Array.Empty<Id<IndexedFolder>>(), ItemIds: Array.Empty<Id<MediaItem>>());

        var result = await CreateHandler().Handle(new ExportPackageCommand(options, Destination), Token);

        Assert.Equal(ExportPackageOutcome.NothingChosen, result.Outcome);
        Assert.Empty(scheduler.Requests);
    }

    public async ValueTask DisposeAsync()
    {
        await library.DisposeAsync();
        folder.Dispose();
    }

    private ExportPackageCommandHandler CreateHandler() =>
        new(exports, NullLogger<ExportPackageCommandHandler>.Instance, new FakeJobSystem(scheduler));
}
