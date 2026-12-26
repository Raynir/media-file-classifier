using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Testing.Libraries;
using MediaFileClassifier.UseCases.Libraries.GetLibraryBackupEstimate;

namespace MediaFileClassifier.UseCases.Tests.Libraries;

/// <summary>
/// The size of a backup of the open library (MFC-193).
/// </summary>
public sealed class GetLibraryBackupEstimateQueryHandlerTests
{
    private readonly FakeLibrarySession session = new();
    private readonly FakeBackupFiles files = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WithoutALibrary_IsNull()
    {
        Assert.Null(await Handle());
        Assert.Null(files.Estimated);
    }

    [Fact]
    public async Task EstimatesTheOpenLibrary()
    {
        await session.SetCurrentAsync(new FakeOpenLibrary(LibraryLayout.For(Path.GetTempPath(), "estimate"), "estimate"));

        Assert.Equal(files.Estimate, await Handle());
        Assert.Same(session.Current, files.Estimated);
    }

    private Task<Infrastructure.Abstractions.LibraryBackups.LibraryBackupEstimate?> Handle() =>
        new GetLibraryBackupEstimateQueryHandler(session, files).Handle(new GetLibraryBackupEstimateQuery(), Token);
}
