using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Testing.Platform;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Export;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.ViewModels.Export;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.LibraryPackages;
using MediaFileClassifier.UseCases.LibraryPackages.ExportOptions;
using MediaFileClassifier.UseCases.LibraryPackages.ExportPackage;

namespace MediaFileClassifier.Ui.Tests.Export;

/// <summary>
/// An export dialog over fakes: the queries, the export command, the job system, the Save dialog, the drive and the toasts.
/// </summary>
internal sealed class ExportBed
{
    public const long Gigabyte = 1L << 30;

    public ExportBed(ExportLibraryInfo? info = null, IReadOnlyList<EmbeddingModelRows>? rows = null)
    {
        Sender = new ExportSender(this) { Info = info ?? Library(), Rows = rows ?? [] };
        Exports = new PackageExports();
        Runner = new MetadataExportRunner(
            Sender,
            Exports,
            Notifications,
            Localizer.Current,
            new RecordingPlatform(),
            Jobs,
            JobSystem,
            Clock,
            post: action => action());
        Runner.Start();
        Space.Free = 100 * Gigabyte;
    }

    public static ModelRegistration Clip { get; } = ModelRegistration.Create("local", "CLIP ViT-B/32", "1", null, 512, DateTimeOffset.UnixEpoch);

    public static ModelRegistration Siglip { get; } = ModelRegistration.Create("local", "SigLIP", "1", null, 768, DateTimeOffset.UnixEpoch);

    public ExportSender Sender { get; }

    public PackageExports Exports { get; }

    public FakeJobProgress Jobs { get; } = new();

    public ExportJobSystem JobSystem { get; } = new();

    public RecordingNotifications Notifications { get; } = new();

    public ManualClock Clock { get; } = new(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc);

    public FakeFileDialogs Dialogs { get; } = new() { SavePath = @"D:\Backups\Photos.mfcpkg" };

    public FakeDriveSpace Space { get; } = new();

    public FakeTextClipboard Clipboard { get; } = new();

    public InMemorySettingsStore Settings { get; } = new();

    public MetadataExportRunner Runner { get; }

    public static ExportLibraryInfo Library(
        int collections = 2,
        int searches = 1,
        IReadOnlyList<ExportModelInfo>? models = null,
        IReadOnlyList<ExportFolderInfo>? folders = null) => new(
            "Photos",
            (folders ?? Folders).Sum(folder => folder.ItemCount),
            folders ?? Folders,
            models ?? [new ExportModelInfo(Clip.Id, Clip.ModelName, 1000, 512, true)],
            collections,
            searches);

    public static IReadOnlyList<ExportFolderInfo> Folders { get; } =
    [
        new(Id<IndexedFolder>.New(), "Trips", 30, false),
        new(Id<IndexedFolder>.New(), "Archive", 12, true),
    ];

    public ExportMetadataViewModel CreateDialog() => new(Sender, Runner, Dialogs, Space, Clipboard, Settings, Localizer.Current, Clock);

    public async Task<ExportMetadataViewModel> OpenAsync(ExportPreset? preset = null)
    {
        var dialog = CreateDialog();
        await dialog.InitializeAsync(preset ?? new ExportPreset(), TestContext.Current.CancellationToken);
        return dialog;
    }

    public void Finish(ProcessingJobState state, LibraryPackageResult? result = null, string? error = null)
    {
        Exports.End(Guid.NewGuid(), new PackageExportOutcome(@"D:\Backups\Photos.mfcpkg", result, error));
        Jobs.Finish(new JobFinishedEventArgs(new JobProgress(Sender.JobId, PackageExportJobs.Job, "Export metadata", [], null), state));
    }

    public static LibraryPackageResult Result(int items = 42, long size = 1_500_000, params Id<ModelRegistration>[] models) =>
        new(Guid.NewGuid(), items, models, size);
}

internal sealed class ExportSender(ExportBed bed) : FakeSender
{
    public ExportLibraryInfo? Info { get; set; }

    public IReadOnlyList<EmbeddingModelRows> Rows { get; set; } = [];

    public ExportPackageOutcome Outcome { get; set; } = ExportPackageOutcome.Started;

    public Id<ProcessingJob> JobId { get; } = Id<ProcessingJob>.New();

    public List<ExportPackageCommand> Started { get; } = [];

    /// <summary>
    /// Gets or sets what runs while the command is handled, after the job is queued: a small export that ends at once.
    /// </summary>
    public Action? WhileStarting { get; set; }

    public List<GetExportEmbeddingsQuery> RowQueries { get; } = [];

    protected override object? Handle(object request)
    {
        switch (request)
        {
            case GetExportOptionsQuery:
                return Info;
            case GetExportEmbeddingsQuery query:
                RowQueries.Add(query);
                return Rows;
            case ExportPackageCommand command:
                if (Outcome == ExportPackageOutcome.Started)
                {
                    Started.Add(command);
                    WhileStarting?.Invoke();
                    return new ExportPackageResult(Outcome, JobId);
                }

                return new ExportPackageResult(Outcome);
            default:
                throw new NotSupportedException(request.GetType().Name);
        }
    }

    public ExportBed Bed => bed;
}

internal sealed class FakeDriveSpace : IDriveSpace
{
    public long Free { get; set; }

    public Dictionary<string, long> ByPath { get; } = new(StringComparer.OrdinalIgnoreCase);

    public (string Drive, long FreeBytes)? Get(string path) =>
        ByPath.TryGetValue(path, out var free) ? ("E:", free) : ("D:", Free);
}

internal sealed class RecordingPlatform : IPlatformServices
{
    public List<FileLocation> Revealed { get; } = [];

    public IAppPaths Paths => throw new NotSupportedException();

    public bool CanRevealInFileExplorer => true;

    public Task<FolderHandle?> PickFolderAsync(string title, CancellationToken cancellationToken = default) => Task.FromResult<FolderHandle?>(null);

    public Task<IReadOnlyList<FileLocation>> PickFilesAsync(FilePickerRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<FileLocation>>([]);

    public Task RevealInFileExplorerAsync(FileLocation location, CancellationToken cancellationToken = default)
    {
        Revealed.Add(location);
        return Task.CompletedTask;
    }

    public Task OpenWithDefaultAppAsync(FileLocation location, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public IDisposable KeepScreenOn() => new MemoryStream();
}

internal sealed class RecordingNotifications : INotificationService
{
    public List<Notification> Sent { get; } = [];

    public void Notify(Notification notification) => Sent.Add(notification);
}
