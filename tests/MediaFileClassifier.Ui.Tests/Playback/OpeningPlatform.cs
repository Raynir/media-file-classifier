using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;

namespace MediaFileClassifier.Ui.Tests.Playback;

/// <summary>A platform that only records what it was asked to open.</summary>
internal sealed class OpeningPlatform : IPlatformServices
{
    public List<FileLocation> Opened { get; } = [];

    public Exception? Failure { get; init; }

    public IAppPaths Paths => throw new NotSupportedException();

    public bool CanRevealInFileExplorer => false;

    public Task<FolderHandle?> PickFolderAsync(string title, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<FileLocation>> PickFilesAsync(FilePickerRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<FileLocation>>([]);

    public Task RevealInFileExplorerAsync(FileLocation location, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task OpenWithDefaultAppAsync(FileLocation location, CancellationToken cancellationToken = default)
    {
        if (Failure is not null)
        {
            return Task.FromException(Failure);
        }

        Opened.Add(location);
        return Task.CompletedTask;
    }

    public IDisposable KeepScreenOn() => throw new NotSupportedException();
}
