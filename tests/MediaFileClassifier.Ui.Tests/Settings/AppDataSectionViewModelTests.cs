using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Settings;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.Tests.Setup;
using MediaFileClassifier.Ui.ViewModels.Settings;
using MediaFileClassifier.UseCases.Libraries.RecentLibraryList;

namespace MediaFileClassifier.Ui.Tests.Settings;

/// <summary>
/// Tests for the App data section of Settings &gt; General (MFC-865, D832): the folder and its size, Open folder, and
/// Remove app data…, which asks, schedules the removal and closes the app, or refuses when a library is inside.
/// </summary>
public sealed class AppDataSectionViewModelTests
{
    private const long DataSize = 3 * 1024 * 1024;
    private static readonly string RecentLibrary = Path.Combine(Path.GetTempPath(), "mfc-tests", "Family.mfc");

    private readonly FakeAppPaths paths = new();
    private readonly FixedUsage usage = new(DataSize);
    private readonly FakeFolderLauncher launcher = new();
    private readonly FakeBrowserSession session = new();
    private readonly AnsweringDialog dialog = new();
    private readonly RecordingExit exit = new();
    private readonly RecordingRemover remover = new();

    [Fact]
    public async Task Shown_ShowsTheFolderAndItsSize()
    {
        var section = Create();

        await section.Measuring;

        Assert.Equal(paths.DataDirectory, section.Folder);
        Assert.Equal(Format.FileSize(DataSize), section.Size);
        Assert.Equal(
            $"Settings, logs, caches and downloaded models are stored in {paths.DataDirectory} ({Format.FileSize(DataSize)}).",
            section.Description);
        Assert.True(section.CanRemove);
    }

    [Fact]
    public async Task WhileMeasuring_ShowsAPlaceholderForTheSize()
    {
        var gate = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        usage.Gate = gate.Task;
        var section = Create();

        Assert.Equal("…", section.Size);
        Assert.Contains("(…)", section.Description, StringComparison.Ordinal);

        gate.SetResult(DataSize);
        await section.Measuring;
        Assert.Equal(Format.FileSize(DataSize), section.Size);
    }

    [Fact]
    public void FfmpegNote_SaysTheFfmpegFolderInTheDataFolderIsKept()
    {
        var section = Create();

        Assert.Contains(((IAppPaths)paths).FfmpegDirectory, section.FfmpegNote, StringComparison.Ordinal);
        Assert.Contains("is kept", section.FfmpegNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OpenFolder_OpensTheDataFolder()
    {
        var section = Create();

        await section.OpenFolderCommand.ExecuteAsync(null);

        Assert.Equal([paths.DataDirectory], launcher.Opened);
    }

    [Fact]
    public async Task Remove_AsksForConfirmation_WithTheSize()
    {
        var section = Create();

        await section.RemoveCommand.ExecuteAsync(null);

        var question = Assert.Single(dialog.Asked);
        Assert.Contains($"downloaded models ({Format.FileSize(DataSize)}), then closes", question.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancel_RemovesNothing_AndKeepsTheAppOpen()
    {
        dialog.Answer = false;
        var section = Create();

        await section.RemoveCommand.ExecuteAsync(null);

        Assert.Single(dialog.Asked);
        Assert.Empty(remover.Scheduled);
        Assert.False(exit.Exited);
        Assert.Equal(string.Empty, section.Status);
    }

    [Fact]
    public async Task Confirm_SchedulesTheRemovalWithTheKnownLibraries_AndClosesTheApp()
    {
        var section = Create();

        await section.RemoveCommand.ExecuteAsync(null);

        var libraries = Assert.Single(remover.Scheduled);
        Assert.Contains(RecentLibrary, libraries);
        Assert.Contains(session.Current!.Layout.RootDirectory, libraries);
        Assert.True(exit.Exited);
        Assert.False(remover.Cancelled);
    }

    [Fact]
    public async Task Confirm_WhenTheExitIsCancelledAfterAll_UnschedulesTheRemoval()
    {
        exit.Closes = false;
        var section = Create();

        await section.RemoveCommand.ExecuteAsync(null);

        Assert.Single(remover.Scheduled);
        Assert.True(exit.Exited);
        Assert.True(remover.Cancelled);
    }

    [Fact]
    public async Task Refresh_MeasuresAgain_AndClearsAnEarlierRefusal()
    {
        remover.Result = new AppDataRemovalCheck(AppDataRemovalStatus.UnsafeFolder);
        var section = Create();
        await section.Measuring;
        await section.RemoveCommand.ExecuteAsync(null);
        usage.Size = 2 * DataSize;

        section.Refresh();
        await section.Measuring;

        Assert.Equal(Format.FileSize(2 * DataSize), section.Size);
        Assert.Equal(string.Empty, section.Status);
    }

    [Fact]
    public async Task Confirm_StayingWithUnsavedChanges_RemovesNothing()
    {
        exit.Leave = false;
        var section = Create();

        await section.RemoveCommand.ExecuteAsync(null);

        Assert.Empty(remover.Scheduled);
        Assert.False(exit.Exited);
    }

    [Fact]
    public async Task Remove_WithALibraryInside_RefusesWithoutAsking_AndSaysWhy()
    {
        remover.Result = new AppDataRemovalCheck(AppDataRemovalStatus.LibraryInside, RecentLibrary);
        var section = Create();

        await section.RemoveCommand.ExecuteAsync(null);

        Assert.Empty(dialog.Asked);
        Assert.Empty(remover.Scheduled);
        Assert.False(exit.Exited);
        Assert.Contains(RecentLibrary, section.Status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Remove_FromAnUnsafeFolder_RefusesWithoutAsking()
    {
        remover.Result = new AppDataRemovalCheck(AppDataRemovalStatus.UnsafeFolder);
        var section = Create();

        await section.RemoveCommand.ExecuteAsync(null);

        Assert.Empty(dialog.Asked);
        Assert.False(exit.Exited);
        Assert.NotEqual(string.Empty, section.Status);
    }

    [Fact]
    public void IsFfmpegMissing_FollowsTheVideoAnalysisCapability_AndRefreshReadsItAgain()
    {
        var capabilities = new FakeFfmpegCapabilities(available: false);
        var section = new AppDataSectionViewModel(paths, usage, launcher, new RecentLibrariesSender(), session, dialog, exit, TestLocalizer.EnUs(), remover, capabilities);
        Assert.True(section.IsFfmpegMissing);

        capabilities.SetAvailable(KnownCapabilities.VideoAnalysis);
        Assert.True(section.IsFfmpegMissing);
        section.Refresh();

        Assert.False(section.IsFfmpegMissing);
    }

    [Fact]
    public void IsFfmpegMissing_WithoutCapabilityInfo_IsFalse() => Assert.False(Create().IsFfmpegMissing);

    [Fact]
    public void MissingExtensions_FollowTheReason_AndRefreshReadsItAgain()
    {
        var capabilities = new FakeFfmpegCapabilities(available: true);
        capabilities.SetUnavailable(KnownCapabilities.HeicImages, CapabilityReasons.HeicExtensionsMissing());
        capabilities.SetUnavailable(KnownCapabilities.AvifImages, CapabilityReasons.NoImageCodecOnPlatform());
        var section = new AppDataSectionViewModel(paths, usage, launcher, new RecentLibrariesSender(), session, dialog, exit, TestLocalizer.EnUs(), remover, capabilities);
        Assert.True(section.IsHeicExtensionMissing);

        // Nothing to install where the app has no decoder for the platform.
        Assert.False(section.IsAvifExtensionMissing);

        capabilities.SetAvailable(KnownCapabilities.HeicImages);
        section.Refresh();

        Assert.False(section.IsHeicExtensionMissing);
    }

    [Fact]
    public void WithoutARemover_RemoveIsNotOffered()
    {
        var section = new AppDataSectionViewModel(paths, usage, launcher, new RecentLibrariesSender(), session, dialog, exit, TestLocalizer.EnUs());

        Assert.False(section.CanRemove);
    }

    private AppDataSectionViewModel Create() =>
        new(paths, usage, launcher, new RecentLibrariesSender(), session, dialog, exit, TestLocalizer.EnUs(), remover);

    private sealed class FixedUsage(long size) : IAppDataUsage
    {
        public Task<long>? Gate { get; set; }

        public long Size { get; set; } = size;

        public Task<long> MeasureAsync(CancellationToken cancellationToken = default) => Gate ?? Task.FromResult(Size);
    }

    private sealed class RecentLibrariesSender : FakeSender
    {
        protected override object? Handle(object request)
        {
            Assert.IsType<GetRecentLibrariesQuery>(request);
            return new List<RecentLibraryItem> { new(new RecentLibrary(RecentLibrary, "Family", DateTimeOffset.UnixEpoch), true) };
        }
    }

    private sealed class AnsweringDialog : IRemoveAppDataDialog
    {
        public bool Answer { get; set; } = true;

        public List<RemoveAppDataConfirmationViewModel> Asked { get; } = [];

        public Task<bool> AskAsync(RemoveAppDataConfirmationViewModel confirmation)
        {
            Asked.Add(confirmation);
            return Task.FromResult(Answer);
        }
    }

    private sealed class RecordingExit : IAppExit
    {
        public bool Leave { get; set; } = true;

        public bool Exited { get; private set; }

        public Task<bool> ConfirmLeaveAsync() => Task.FromResult(Leave);

        public bool Closes { get; set; } = true;

        public Task<bool> ExitAsync()
        {
            Exited = true;
            return Task.FromResult(Closes);
        }
    }

    private sealed class RecordingRemover : IAppDataRemover
    {
        public AppDataRemovalCheck Result { get; set; } = AppDataRemovalCheck.Allowed;

        public List<IReadOnlyCollection<string>> Scheduled { get; } = [];

        public bool Cancelled { get; private set; }

        public void CancelScheduledRemoval() => Cancelled = true;

        public AppDataRemovalCheck Check(IReadOnlyCollection<string> libraryFolders) => Result;

        public AppDataRemovalCheck ScheduleRemovalOnExit(IReadOnlyCollection<string> libraryFolders)
        {
            if (Result.Status == AppDataRemovalStatus.Allowed)
            {
                Scheduled.Add(libraryFolders);
            }

            return Result;
        }
    }
}
