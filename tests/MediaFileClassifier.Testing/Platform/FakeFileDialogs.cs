using MediaFileClassifier.Infrastructure.Abstractions.Platform;

namespace MediaFileClassifier.Testing.Platform;

/// <summary>
/// An <see cref="IFileDialogs"/> that shows nothing: it answers with the path set in <see cref="SavePath"/> or
/// <see cref="OpenPath"/> (<see langword="null"/> is the user cancelling), and records what it was asked.
/// </summary>
public sealed class FakeFileDialogs : IFileDialogs
{
    /// <summary>
    /// Gets or sets the path the Save dialog returns, or <see langword="null"/> when the user cancels.
    /// </summary>
    public string? SavePath { get; set; }

    /// <summary>
    /// Gets or sets the path the Open dialog returns, or <see langword="null"/> when the user cancels.
    /// </summary>
    public string? OpenPath { get; set; }

    /// <summary>
    /// Gets or sets the error each dialog fails with, or <see langword="null"/> to answer.
    /// </summary>
    public Exception? Error { get; set; }

    /// <summary>
    /// Gets the Save requests, in order.
    /// </summary>
    public List<SaveFileRequest> SaveRequests { get; } = [];

    /// <summary>
    /// Gets the Open requests, in order.
    /// </summary>
    public List<OpenFileRequest> OpenRequests { get; } = [];

    /// <inheritdoc />
    public Task<string?> PickSaveFileAsync(SaveFileRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        SaveRequests.Add(request);
        return Error is null ? Task.FromResult(SavePath) : Task.FromException<string?>(Error);
    }

    /// <inheritdoc />
    public Task<string?> PickOpenFileAsync(OpenFileRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        OpenRequests.Add(request);
        return Error is null ? Task.FromResult(OpenPath) : Task.FromException<string?>(Error);
    }
}
