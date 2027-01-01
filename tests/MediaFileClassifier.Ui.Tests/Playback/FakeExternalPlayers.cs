using MediaFileClassifier.Infrastructure.Abstractions.Playback;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;

namespace MediaFileClassifier.Ui.Tests.Playback;

/// <summary>Players that are "installed" as the test says, and records what was started.</summary>
internal sealed class FakeExternalPlayers : IExternalPlayers
{
    public Dictionary<VideoPlayerKind, string> Installed { get; } = [];

    public HashSet<string> Programs { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<ExternalPlayerLaunch> Started { get; } = [];

    public ExternalPlayerStart Result { get; set; } = ExternalPlayerStart.Started;

    public void Install(VideoPlayerKind kind, string path)
    {
        Installed[kind] = path;
        Programs.Add(path);
    }

    public string? Find(VideoPlayerKind kind) => Installed.GetValueOrDefault(kind);

    public bool Exists(string programPath) => Programs.Contains(programPath);

    public Task<ExternalPlayerStart> StartAsync(ExternalPlayerLaunch launch, CancellationToken cancellationToken = default)
    {
        Started.Add(launch);
        return Task.FromResult(Result);
    }
}
