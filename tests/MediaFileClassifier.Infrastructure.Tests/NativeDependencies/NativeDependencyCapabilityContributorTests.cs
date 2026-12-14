using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.NativeDependencies;
using MediaFileClassifier.Infrastructure.Capabilities;
using MediaFileClassifier.Infrastructure.NativeDependencies;
using Microsoft.Extensions.Logging.Abstractions;
using MediaFileClassifier.Testing.Timing;

namespace MediaFileClassifier.Infrastructure.Tests.NativeDependencies;

/// <summary>
/// Tests for <see cref="NativeDependencyCapabilityContributor"/>, one per native-dependency flag.
/// </summary>
public sealed class NativeDependencyCapabilityContributorTests
{
    private static readonly CapabilityDefinition Transcription = new("test.transcription", "Transcription");

    [Fact]
    public async Task VideoAnalysis_FfmpegRemoved_IsUnavailableWithClearMessage()
    {
        var emptyDirectory = Path.Combine(Path.GetTempPath(), "mfc-tests", Guid.NewGuid().ToString("N"));

        var capabilities = await RefreshAsync(new FfmpegProbe([emptyDirectory]));

        var flag = capabilities.Get(KnownCapabilities.VideoAnalysis);
        Assert.False(flag.IsAvailable);
        Assert.Equal(CapabilityReasons.FfmpegMissing(), flag.Reason);
    }

    [Fact]
    public async Task VideoAnalysis_FfmpegFound_IsAvailable()
    {
        var capabilities = await RefreshAsync(
            new FakeProbe("FFmpeg", [KnownCapabilities.VideoAnalysis], NativeDependencyStatus.Available("7.1", @"C:\ffmpeg.exe")));

        var flag = capabilities.Get(KnownCapabilities.VideoAnalysis);
        Assert.True(flag.IsAvailable);
        Assert.Null(flag.Reason);
    }

    [Fact]
    public async Task ProbeThatThrows_DisablesItsCapabilitiesAndKeepsOthers()
    {
        var capabilities = await RefreshAsync(
            new FakeProbe("Whisper", [Transcription], exception: new DllNotFoundException("whisper.dll")),
            new FakeProbe("FFmpeg", [KnownCapabilities.VideoAnalysis], NativeDependencyStatus.Available("7.1", null)));

        Assert.Equal(CapabilityReasons.FailedToLoad("Whisper"), capabilities.Get(Transcription).Reason);
        Assert.True(capabilities.Get(KnownCapabilities.VideoAnalysis).IsAvailable);
    }

    [Fact]
    public async Task CapabilityWithSeveralDependencies_NeedsAllOfThem()
    {
        var capabilities = await RefreshAsync(
            new FakeProbe("FFmpeg", [Transcription], NativeDependencyStatus.Available("7.1", null)),
            new FakeProbe("Whisper", [Transcription], NativeDependencyStatus.Unavailable(CapabilityReasons.FailedToLoad("Whisper"))));

        var flag = capabilities.Get(Transcription);
        Assert.False(flag.IsAvailable);
        Assert.Equal(CapabilityReasons.FailedToLoad("Whisper"), flag.Reason);
    }

    [Fact]
    public async Task UnavailableStatusWithoutProblem_StillDisablesWithAReason()
    {
        var capabilities = await RefreshAsync(
            new FakeProbe("Whisper", [Transcription], new NativeDependencyStatus(false, null, null, null, null)));

        var flag = capabilities.Get(Transcription);
        Assert.False(flag.IsAvailable);
        Assert.Equal(CapabilityReasons.FailedToLoad("Whisper"), flag.Reason);
    }

    private static async Task<CapabilityService> RefreshAsync(params INativeDependencyProbe[] probes)
    {
        var contributor = new NativeDependencyCapabilityContributor(probes, NullLogger<NativeDependencyCapabilityContributor>.Instance);
        var capabilities = new CapabilityService([contributor], NullLogger<CapabilityService>.Instance);
        await capabilities.RefreshAsync(TestContext.Current.CancellationToken);
        return capabilities;
    }

    [Fact]
    public async Task BackgroundProbe_DoesNotHoldUpTheRefresh_AndSetsItsFlagWhenDone()
    {
        var gate = new TaskCompletionSource<NativeDependencyStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var contributor = Contributor(
            new FakeProbe("FFmpeg", [KnownCapabilities.VideoAnalysis], NativeDependencyStatus.Available("7.1", null)),
            new FakeProbe("LibVLC", [KnownCapabilities.VideoPlayback], pending: gate.Task));
        var capabilities = new CapabilityService([contributor], NullLogger<CapabilityService>.Instance);

        await capabilities.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.True(capabilities.Get(KnownCapabilities.VideoAnalysis).IsAvailable);
        var playback = Assert.Single(capabilities.Flags, flag => flag.Id == KnownCapabilities.VideoPlayback.Id);
        Assert.False(playback.IsAvailable);
        Assert.Equal(CapabilityReasons.NotCheckedYet(), playback.Reason);
        Assert.False(contributor.BackgroundProbes.IsCompleted);

        gate.SetResult(NativeDependencyStatus.Available("3.0", null));
        await contributor.BackgroundProbes.WaitAsync(TestWait.Scale(TestWait.DefaultTimeout), TestContext.Current.CancellationToken);

        Assert.True(capabilities.Get(KnownCapabilities.VideoPlayback).IsAvailable);
    }

    [Fact]
    public async Task CapabilityWithABackgroundDependency_WaitsForItAndNeedsAllOfThem()
    {
        var gate = new TaskCompletionSource<NativeDependencyStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var contributor = Contributor(
            new FakeProbe("FFmpeg", [Transcription], NativeDependencyStatus.Available("7.1", null)),
            new FakeProbe("Whisper", [Transcription], pending: gate.Task));
        var capabilities = new CapabilityService([contributor], NullLogger<CapabilityService>.Instance);

        await capabilities.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(CapabilityReasons.NotCheckedYet(), capabilities.Get(Transcription).Reason);

        gate.SetResult(NativeDependencyStatus.Unavailable(CapabilityReasons.FailedToLoad("Whisper")));
        await contributor.BackgroundProbes.WaitAsync(TestWait.Scale(TestWait.DefaultTimeout), TestContext.Current.CancellationToken);

        Assert.Equal(CapabilityReasons.FailedToLoad("Whisper"), capabilities.Get(Transcription).Reason);
    }

    [Fact]
    public async Task BackgroundProbeThatThrows_DisablesItsCapability()
    {
        var contributor = Contributor(
            new FakeProbe("LibVLC", [KnownCapabilities.VideoPlayback], pending: Task.FromException<NativeDependencyStatus>(new DllNotFoundException("libvlc.dll"))));
        var capabilities = new CapabilityService([contributor], NullLogger<CapabilityService>.Instance);

        await capabilities.RefreshAsync(TestContext.Current.CancellationToken);
        await contributor.BackgroundProbes.WaitAsync(TestWait.Scale(TestWait.DefaultTimeout), TestContext.Current.CancellationToken);

        Assert.Equal(CapabilityReasons.FailedToLoad("LibVLC"), capabilities.Get(KnownCapabilities.VideoPlayback).Reason);
    }

    private static NativeDependencyCapabilityContributor Contributor(params INativeDependencyProbe[] probes)
        => new(probes, NullLogger<NativeDependencyCapabilityContributor>.Instance);

    private sealed class FakeProbe(
        string name,
        IReadOnlyList<CapabilityDefinition> capabilities,
        NativeDependencyStatus? status = null,
        Exception? exception = null,
        Task<NativeDependencyStatus>? pending = null) : INativeDependencyProbe
    {
        public string DependencyName => name;

        public IReadOnlyList<CapabilityDefinition> Capabilities => capabilities;

        public bool RunsInBackground => pending is not null;

        public Task<NativeDependencyStatus> ProbeAsync(CancellationToken cancellationToken)
            => pending ?? (exception is null ? Task.FromResult(status!) : Task.FromException<NativeDependencyStatus>(exception));
    }
}
