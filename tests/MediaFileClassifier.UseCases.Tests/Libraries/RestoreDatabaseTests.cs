using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.UseCases.Libraries.OpenLibrary;
using MediaFileClassifier.UseCases.Libraries.RestoreLibrary;
using MediaFileClassifier.UseCases.Maintenance.CheckIntegrity;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.UseCases.Tests.Libraries;

/// <summary>
/// Tests for restoring only the database of the open library (MFC-1196). With real files: <c>RestoreLibraryTests</c>.
/// </summary>
public sealed class RestoreDatabaseTests : IDisposable
{
    private readonly TemporaryFolder folder = new();
    private readonly FakeLibraryStore store = new();
    private readonly FakeLibrarySession session = new();
    private readonly CheckHook check = new();
    private readonly ServiceProvider services;
    private readonly LibraryLayout layout;
    private readonly string backup;
    private readonly string kept;

    public RestoreDatabaseTests()
    {
        services = new ServiceCollection()
            .AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>))
            .AddUseCases()
            .AddSingleton<ILibraryStore>(store)
            .AddSingleton<ILibrarySession>(session)
            .AddSingleton<ISettingsService>(new FakeSettingsService())
            .AddSingleton<ILibraryLocations>(new FakeLibraryLocations())
            .AddSingleton<ISettingsStore>(new InMemorySettingsStore())
            .AddSingleton<IMediaFileSource>(new FakeFolderSource())
            .AddSingleton<ILibraryRestoreFiles>(new FakeLibraryRestoreFiles())
            .AddSingleton(check)
            .AddTransient<IRequestHandler<CheckLibraryIntegrityQuery, IntegrityReport>, CheckAfterCleanUp>()
            .BuildServiceProvider();

        layout = LibraryLayout.FromDirectory(folder.Combine("Family.mfc"));
        Directory.CreateDirectory(layout.BackupsDirectory);
        backup = Path.Combine(layout.BackupsDirectory, "library-v1.db");
        kept = Path.Combine(layout.BackupsDirectory, "library-damaged.db");
        File.WriteAllText(backup, "backup");
        File.WriteAllText(kept, "old");
        File.WriteAllText(layout.DatabasePath, "restored");
    }

    private ISender Sender => services.GetRequiredService<ISender>();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Restore_TheCleanUpDoesntWaitForTheIntegrityCheck()
    {
        await Sender.Send(new OpenLibraryCommand(layout.RootDirectory), Token);

        var result = await Sender.Send(new RestoreDatabaseCommand(backup, IsDamaged: true), Token);

        Assert.Null(result.Failure);
        Assert.NotNull(result.Report);
        Assert.Equal(kept, result.DamagedPath);
    }

    // MFC-365: the database is replaced, so the caller must hear that, and where the old one is.
    [Fact]
    public async Task Restore_TheCheckCantRun_StillSaysWhereTheOldDatabaseIs()
    {
        await Sender.Send(new OpenLibraryCommand(layout.RootDirectory), Token);
        check.Before = () => throw new ObjectDisposedException("library");

        var result = await Sender.Send(new RestoreDatabaseCommand(backup, IsDamaged: true), Token);

        Assert.True(result.Succeeded);
        Assert.Null(result.Report);
        Assert.Equal(kept, result.DamagedPath);
    }

    [Fact]
    public async Task Restore_AnotherLibraryIsOpenedDuringTheCheck_DoesntReportOnThatOne()
    {
        await Sender.Send(new OpenLibraryCommand(layout.RootDirectory), Token);
        check.Before = () => Sender.Send(new OpenLibraryCommand(folder.Combine("Other.mfc")), Token);

        var result = await Sender.Send(new RestoreDatabaseCommand(backup, IsDamaged: true), Token);

        Assert.True(result.Succeeded);
        Assert.Null(result.Report);
        Assert.Equal(kept, result.DamagedPath);
    }

    [Theory]
    [InlineData("nothing moved")]
    [InlineData("stopped after the database")]
    [InlineData("the kept one is gone")]
    public async Task Restore_NotPutBack_NamesTheOldDatabase(string putBack)
    {
        await Sender.Send(new OpenLibraryCommand(layout.RootDirectory), Token);
        store.Failure = new IOException("It doesn't open.");
        store.OnPutBack = path =>
        {
            switch (putBack)
            {
                case "nothing moved":
                    throw new IOException("In use.");
                case "stopped after the database":
                    File.Move(path, layout.DatabasePath, overwrite: true);
                    throw new IOException("In use.");
                default:
                    File.Delete(path);
                    throw new FileNotFoundException("Gone.", path);
            }
        };

        var result = await Sender.Send(new RestoreDatabaseCommand(backup, IsDamaged: true), Token);

        Assert.Equal(RestoreLibraryFailure.NotPutBack, result.Failure);
        Assert.Equal(putBack == "stopped after the database" ? layout.DatabasePath : kept, result.DamagedPath);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        services.Dispose();
        folder.Dispose();
    }

    private sealed class CheckHook
    {
        public Func<Task> Before { get; set; } = () => Task.CompletedTask;
    }

    // Ends only when the clean-up that the opened library started has ended.
    private sealed class CheckAfterCleanUp(KeptLibraryCleanup cleanup, CheckHook hook) : IRequestHandler<CheckLibraryIntegrityQuery, IntegrityReport>
    {
        public async Task<IntegrityReport> Handle(CheckLibraryIntegrityQuery request, CancellationToken cancellationToken)
        {
            await cleanup.Running.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            await hook.Before();
            return new IntegrityReport([]);
        }
    }
}
