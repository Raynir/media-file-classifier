using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.AI.Models;

/// <summary>
/// Downloads catalogue models over HTTPS into the model store's <c>.downloads</c> folder, checks each file's size and
/// SHA-256 as it arrives, then has the store move them in with <see cref="ModelImportRequest.MoveSourceFiles"/>
/// (E06-S12-T02). Downloads run one at a time, and an interrupted one resumes (E19-S03-T02).
/// </summary>
/// <remarks>
/// The temporary files sit on the store's own volume, so the move into the store is a rename, and the free-space check
/// looks at the right drive. Each tier downloads into <c>.downloads\&lt;model&gt;\&lt;version&gt;\&lt;tier&gt;</c>, which a
/// successful download deletes. An interrupted download (network failure, cancel, crash) keeps its files, and the next
/// download of the tier hashes them and asks the server for the rest with an HTTP range request. A network failure is
/// retried a few times within one download. A file with the wrong size or hash is deleted, so it starts again.
/// Folders not written for <see cref="AbandonedAge"/> are deleted by the next download.
/// </remarks>
public sealed partial class ModelDownloader : IModelDownloader, IDisposable
{
    /// <summary>
    /// Name of the store's subfolder that holds downloads in progress.
    /// </summary>
    internal const string DownloadsFolderName = ".downloads";

    private const int BufferSize = 1 << 20;

    // Windows ERROR_HANDLE_DISK_FULL and ERROR_DISK_FULL, as HResults; ENOSPC elsewhere.
    private const int HandleDiskFull = unchecked((int)0x80070027);
    private const int DiskFull = unchecked((int)0x80070070);
    private const int NoSpace = 28;

    /// <summary>
    /// Room kept free beyond the model's size, so the download doesn't fill the disk to the last byte.
    /// </summary>
    private const long FreeSpaceMargin = 100L * 1024 * 1024;

    /// <summary>
    /// How many times a network failure is retried within one download (E19-S03-T02).
    /// </summary>
    private const int NetworkRetries = 3;

    /// <summary>
    /// A folder in <c>.downloads</c> whose files haven't changed for this long is an interrupted download nobody
    /// resumed, and is deleted.
    /// </summary>
    private static readonly TimeSpan AbandonedAge = TimeSpan.FromDays(7);

    private readonly IModelStore store;
    private readonly HttpClient httpClient;
    private readonly bool ownsClient;
    private readonly TimeSpan stallTimeout;
    private readonly Func<string, long?> getFreeSpace;
    private readonly TimeSpan retryDelay;
    private readonly ILogger logger;
    private readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>
    /// Initializes a new instance of the <see cref="ModelDownloader"/> class.
    /// </summary>
    /// <param name="store">The model store.</param>
    /// <param name="logger">Logger.</param>
    public ModelDownloader(IModelStore store, ILogger<ModelDownloader>? logger = null)
        : this(store, new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.None }, TimeSpan.FromMinutes(1), GetFreeSpace, logger, TimeSpan.FromSeconds(2))
    {
        ownsClient = true;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ModelDownloader"/> class with a given HTTP handler.
    /// </summary>
    /// <param name="store">The model store.</param>
    /// <param name="handler">The HTTP handler.</param>
    /// <param name="stallTimeout">How long a download may receive nothing before it fails.</param>
    /// <param name="getFreeSpace">Free bytes on the drive of a folder, or <see langword="null"/> if unknown.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="retryDelay">The delay before the first retry of a network failure; it doubles for each retry.</param>
    internal ModelDownloader(IModelStore store, HttpMessageHandler handler, TimeSpan stallTimeout, Func<string, long?> getFreeSpace, ILogger? logger = null, TimeSpan? retryDelay = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(getFreeSpace);

        this.store = store;

        // The whole download can take long on a slow line; a stalled one is caught by the stall timeout instead.
        httpClient = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("MediaFileClassifier");
        this.stallTimeout = stallTimeout;
        this.getFreeSpace = getFreeSpace;
        this.retryDelay = retryDelay ?? TimeSpan.Zero;
        this.logger = logger ?? NullLogger.Instance;
    }

    private string DownloadsDirectory => Path.Combine(store.RootDirectory, DownloadsFolderName);

    /// <inheritdoc />
    public async Task<InstalledModel> DownloadAsync(
        ModelCatalogEntry entry,
        string tierId,
        IProgress<ModelDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var tier = entry.GetTier(tierId);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? folder = null;
        var finished = false;
        try
        {
            folder = GetDownloadFolder(entry, tier);
            if (await store.FindAsync(entry.ModelId, entry.Version, tier.TierId, cancellationToken).ConfigureAwait(false) is not null)
            {
                finished = true;
                throw new ModelDownloadException(ModelDownloadFailure.Install, $"{entry.DisplayName} ({tier.DisplayName}) is already installed.");
            }

            DeleteAbandonedDownloads(folder);
            var resumed = GetDownloadedBytes(folder, tier);
            EnsureFreeSpace(entry, tier, resumed);
            Directory.CreateDirectory(folder);
            LogDownloadStarted(entry.ModelId, entry.Version, tier.TierId, tier.Size, resumed);

            var sources = new List<ModelFileSource>();
            long done = 0;
            foreach (var file in tier.Files)
            {
                var path = Path.Combine(folder, file.FileName);
                var offset = done;
                await DownloadFileWithRetriesAsync(file, path, bytes => progress?.Report(new(ModelDownloadPhase.Downloading, offset + bytes, tier.Size)), cancellationToken)
                    .ConfigureAwait(false);
                done += file.Size;
                sources.Add(new ModelFileSource(file.Role, path, file.Sha256, file.FileName));
            }

            var request = new ModelImportRequest(entry.ModelId, entry.Version, tier.TierId, entry.DisplayName, sources)
            {
                License = entry.License,
                Source = entry.Source.ToString(),
                MoveSourceFiles = true,
            };
            var installing = progress is null ? null : new InstallProgress(progress, tier.Size);
            try
            {
                var model = await store.ImportAsync(request, installing, cancellationToken).ConfigureAwait(false);
                finished = true;
                LogDownloadFinished(entry.ModelId, entry.Version);
                return model;
            }
            catch (ModelStoreException ex)
            {
                // The files were checked as they arrived, so this is e.g. a parallel import of the same model.
                throw new ModelDownloadException(ModelDownloadFailure.Install, $"{entry.DisplayName} couldn't be installed: {ex.Message}", ex);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            LogDownloadCancelled(entry.ModelId, entry.Version);
            throw;
        }
        catch (ModelDownloadException ex)
        {
            LogDownloadFailed(ex, entry.ModelId, entry.Version, ex.Failure);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // E.g. the store's folder can't be written, or a file is locked while it's moved in.
            var failure = ex is IOException io && IsDiskFull(io)
                ? DiskFullException(entry, ex)
                : new ModelDownloadException(ModelDownloadFailure.Install, $"{entry.DisplayName} couldn't be saved in {store.RootDirectory}: {ex.Message}", ex);
            LogDownloadFailed(ex, entry.ModelId, entry.Version, failure.Failure);
            throw failure;
        }
        finally
        {
            // An interrupted download keeps its files, so the next one resumes them (E19-S03-T02).
            if (finished && folder is not null)
            {
                DeleteFinishedDownload(folder);
            }

            gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (ownsClient)
        {
            httpClient.Dispose();
        }

        gate.Dispose();
    }

    private static long? GetFreeSpace(string directory)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(directory));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsDiskFull(IOException exception) =>
        OperatingSystem.IsWindows() ? exception.HResult is HandleDiskFull or DiskFull : exception.HResult == NoSpace;

    private static ModelDownloadException DiskFullException(ModelCatalogEntry entry, Exception? inner = null) =>
        new(ModelDownloadFailure.DiskFull, $"There isn't enough free disk space for {entry.DisplayName}.", inner);

    private static ModelDownloadException NetworkException(ModelCatalogFile file, string problem, Exception? inner = null) =>
        new(ModelDownloadFailure.Network, $"{file.FileName} couldn't be downloaded from {file.Url.Host}: {problem}", inner);

    private static ModelDownloadException MismatchException(ModelCatalogFile file, string problem) =>
        new(ModelDownloadFailure.HashMismatch, $"{file.FileName} arrived damaged or isn't the expected file: {problem}");

    /// <summary>
    /// Bytes of a tier's files already in its download folder, as far as they fit the catalogued sizes.
    /// </summary>
    private static long GetDownloadedBytes(string folder, ModelTier tier)
    {
        long bytes = 0;
        foreach (var file in tier.Files)
        {
            var info = new FileInfo(Path.Combine(folder, file.FileName));
            if (info.Exists && info.Length <= file.Size)
            {
                bytes += info.Length;
            }
        }

        return bytes;
    }

    /// <summary>
    /// Hashes the bytes of a file a previous download left, or deletes it if it's longer than the catalogued size.
    /// </summary>
    /// <returns>The bytes hashed: where the download resumes.</returns>
    private static async Task<long> HashExistingAsync(string path, ModelCatalogFile file, IncrementalHash hash, byte[] buffer, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            return 0;
        }

        if (info.Length > file.Size)
        {
            File.Delete(path);
            return 0;
        }

        var existing = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using (existing.ConfigureAwait(false))
        {
            long length = 0;
            int read;
            while ((read = await existing.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                length += read;
            }

            return length;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next download hashes it again and rejects it.
        }
    }

    private string GetDownloadFolder(ModelCatalogEntry entry, ModelTier tier)
    {
        // The catalogue checks that the ID, version and tier ID are plain names (ModelCatalog.Validate); this guards
        // the folder against an entry built elsewhere.
        var folder = Path.GetFullPath(Path.Combine(DownloadsDirectory, entry.ModelId, entry.Version, tier.TierId));
        var root = Path.GetFullPath(DownloadsDirectory) + Path.DirectorySeparatorChar;
        if (!folder.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            || Path.GetRelativePath(root, folder).Split(Path.DirectorySeparatorChar).Length != 3
            || new[] { entry.ModelId, entry.Version, tier.TierId }.Any(name => name is "." or ".." || name.IndexOfAny([.. Path.GetInvalidFileNameChars(), '/', '\\']) >= 0))
        {
            throw new ModelDownloadException(ModelDownloadFailure.Install, $"{entry.DisplayName} ({tier.DisplayName}) has a name that can't be a folder.");
        }

        return folder;
    }

    /// <summary>
    /// Downloads one file, retrying a network failure up to <see cref="NetworkRetries"/> times after a growing delay.
    /// Each try resumes from where the file got to.
    /// </summary>
    private async Task DownloadFileWithRetriesAsync(ModelCatalogFile file, string path, Action<long> onProgress, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await DownloadFileAsync(file, path, onProgress, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (ModelDownloadException ex) when (ex.Failure == ModelDownloadFailure.Network && attempt <= NetworkRetries && !cancellationToken.IsCancellationRequested)
            {
                var delay = retryDelay * (1 << (attempt - 1));
                LogRetrying(ex, file.FileName, attempt, NetworkRetries, delay.TotalSeconds);
                await Task.Delay(delay, TimeProvider.System, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task DownloadFileAsync(ModelCatalogFile file, string path, Action<long> onProgress, CancellationToken cancellationToken)
    {
        var resumed = File.Exists(path);
        try
        {
            await DownloadFileCoreAsync(file, path, onProgress, restartOnBadRange: true, cancellationToken).ConfigureAwait(false);
            return;
        }
        catch (ModelDownloadException ex) when (ex.Failure == ModelDownloadFailure.HashMismatch)
        {
            // A damaged file isn't resumed: the next try starts it again.
            TryDeleteFile(path);
            if (!resumed)
            {
                throw;
            }

            // The bytes kept from an earlier try may be what was damaged (e.g. a power loss), so start once from zero.
            LogResumedFileDamaged(ex, file.FileName);
        }

        try
        {
            await DownloadFileCoreAsync(file, path, onProgress, restartOnBadRange: true, cancellationToken).ConfigureAwait(false);
        }
        catch (ModelDownloadException ex) when (ex.Failure == ModelDownloadFailure.HashMismatch)
        {
            TryDeleteFile(path);
            throw;
        }
    }

    private async Task DownloadFileCoreAsync(ModelCatalogFile file, string path, Action<long> onProgress, bool restartOnBadRange, CancellationToken cancellationToken)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var saving = false;
        try
        {
            var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            try
            {
                var buffer = new byte[BufferSize];
                saving = true;
                var received = await HashExistingAsync(path, file, hash, buffer, cancellationToken).ConfigureAwait(false);
                saving = false;

                // The stall timer starts once the existing bytes are hashed, which can take long on a slow drive.
                stall.CancelAfter(stallTimeout);
                if (received < file.Size)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, file.Url);
                    if (received > 0)
                    {
                        request.Headers.Range = new RangeHeaderValue(received, null);
                    }

                    using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
                    var append = received > 0;
                    if (append && (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) && !IsResumedFrom(response, received, file.Size))
                    {
                        if (response.StatusCode is HttpStatusCode.RequestedRangeNotSatisfiable or HttpStatusCode.PartialContent)
                        {
                            // The server can't resume where the file got to: start it again, once.
                            if (!restartOnBadRange)
                            {
                                throw NetworkException(file, $"the server answered {(int)response.StatusCode} to a request for the rest of the file.");
                            }

                            LogRestarting(file.FileName, (int)response.StatusCode);
                            TryDeleteFile(path);
                            response.Dispose();
                            hash.Dispose();
                            await DownloadFileCoreAsync(file, path, onProgress, restartOnBadRange: false, cancellationToken).ConfigureAwait(false);
                            return;
                        }

                        // A server without range support sends the whole file again (200).
                        append = false;
                        received = 0;
                        hash.Dispose();
                        hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        LogRestarting(file.FileName, (int)response.StatusCode);
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        throw NetworkException(file, $"the server answered {(int)response.StatusCode} {response.ReasonPhrase}.");
                    }

                    if (response.Content.Headers.ContentLength is { } length && length != file.Size - received)
                    {
                        throw MismatchException(file, $"the server sends {length:N0} bytes, but {file.Size - received:N0} were expected.");
                    }

                    onProgress(received);
                    var source = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
                    await using (source.ConfigureAwait(false))
                    {
                        saving = true;
                        var target = new FileStream(path, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous);
                        await using (target.ConfigureAwait(false))
                        {
                            int read;
                            saving = false;
                            while ((read = await source.ReadAsync(buffer, stall.Token).ConfigureAwait(false)) > 0)
                            {
                                stall.CancelAfter(stallTimeout);
                                if (received + read > file.Size)
                                {
                                    throw MismatchException(file, $"more than the expected {file.Size:N0} bytes arrived.");
                                }

                                received += read;
                                hash.AppendData(buffer, 0, read);
                                saving = true;
                                await target.WriteAsync(buffer.AsMemory(0, read), stall.Token).ConfigureAwait(false);
                                saving = false;
                                onProgress(received);
                            }
                        }
                    }

                    if (received != file.Size)
                    {
                        // The connection ended early: the next try resumes from here.
                        throw NetworkException(file, $"only {received:N0} of {file.Size:N0} bytes arrived.");
                    }
                }
                else
                {
                    onProgress(received);
                }

                var sha256 = Convert.ToHexStringLower(hash.GetHashAndReset());
                if (!string.Equals(sha256, file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw MismatchException(file, $"its SHA-256 is {sha256}, but {file.Sha256.ToLowerInvariant()} was expected.");
                }
            }
            finally
            {
                hash.Dispose();
            }
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw NetworkException(file, $"nothing arrived for {stallTimeout.TotalSeconds:N0} seconds.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw NetworkException(file, ex.Message, ex);
        }
        catch (IOException ex) when (IsDiskFull(ex))
        {
            throw new ModelDownloadException(ModelDownloadFailure.DiskFull, $"There isn't enough free disk space for {file.FileName}.", ex);
        }
        catch (IOException ex) when (!saving)
        {
            throw NetworkException(file, ex.Message, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModelDownloadException(ModelDownloadFailure.Install, $"{file.FileName} couldn't be saved to {path}: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Gets whether a response to a range request carries the rest of the file from <paramref name="offset"/>.
    /// </summary>
    private static bool IsResumedFrom(HttpResponseMessage response, long offset, long size) =>
        response.StatusCode == HttpStatusCode.PartialContent
        && response.Content.Headers.ContentRange is { HasRange: true } range
        && range.From == offset
        && (range.To is null || range.To == size - 1)
        && (range.Length is null || range.Length == size);

    private void EnsureFreeSpace(ModelCatalogEntry entry, ModelTier tier, long downloaded)
    {
        Directory.CreateDirectory(store.RootDirectory);
        var needed = tier.Size - downloaded + FreeSpaceMargin;
        if (getFreeSpace(store.RootDirectory) is { } free && free < needed)
        {
            throw new ModelDownloadException(
                ModelDownloadFailure.DiskFull,
                $"{entry.DisplayName} needs {FormatSize(needed)} of free space, but the drive has {FormatSize(free)}.");
        }
    }

    /// <summary>
    /// Deletes download folders whose files all haven't been written for <see cref="AbandonedAge"/>, and empty ones,
    /// except the folder of the download that is starting. Each abandoned subtree goes in one recursive delete, so a
    /// parent isn't left behind while Windows still finishes deleting a child.
    /// </summary>
    private void DeleteAbandonedDownloads(string current)
    {
        if (!Directory.Exists(DownloadsDirectory))
        {
            return;
        }

        var cutoff = DateTime.UtcNow - AbandonedAge;
        var keep = Path.GetFullPath(current);
        try
        {
            foreach (var directory in Directory.GetDirectories(DownloadsDirectory))
            {
                Visit(directory);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogCleanupFailed(ex, DownloadsDirectory);
        }

        void Visit(string directory)
        {
            string[] children;
            try
            {
                if (IsAbandoned(directory))
                {
                    TryDeleteDirectory(directory);
                    return;
                }

                children = Directory.GetDirectories(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // E.g. a folder that can't be read: leave it, and go on with the others.
                LogCleanupFailed(ex, directory);
                return;
            }

            foreach (var child in children)
            {
                Visit(child);
            }
        }

        bool IsAbandoned(string directory)
        {
            var full = Path.GetFullPath(directory);
            return !string.Equals(full, keep, StringComparison.OrdinalIgnoreCase)
                && !keep.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && Directory.GetFiles(directory).All(file => File.GetLastWriteTimeUtc(file) < cutoff)
                && Directory.GetDirectories(directory).All(IsAbandoned);
        }
    }

    /// <summary>
    /// Deletes a finished download's folder with its model and version folders when nothing else is in them, in one
    /// recursive delete.
    /// </summary>
    private void DeleteFinishedDownload(string folder)
    {
        var root = Path.GetFullPath(DownloadsDirectory);
        var target = Path.GetFullPath(folder);
        if (!Directory.Exists(target))
        {
            return;
        }

        try
        {
            for (var parent = Path.GetDirectoryName(target);
                parent is not null && parent.Length > root.Length && IsOnlyEntry(parent, target);
                parent = Path.GetDirectoryName(parent))
            {
                target = parent;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogCleanupFailed(ex, target);
        }

        TryDeleteDirectory(target);
    }

    private static bool IsOnlyEntry(string parent, string child)
    {
        var entries = Directory.GetFileSystemEntries(parent);
        return entries.Length == 1 && string.Equals(Path.GetFullPath(entries[0]), child, StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatSize(long bytes) => $"{bytes / (1024.0 * 1024 * 1024):0.0} GB";

    private void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next download deletes it once it's abandoned.
            LogCleanupFailed(ex, directory);
        }
    }

    /// <summary>
    /// Passes the store's byte count on as install progress, in order, on the reporting thread.
    /// </summary>
    private sealed class InstallProgress(IProgress<ModelDownloadProgress> progress, long total) : IProgress<long>
    {
        public void Report(long value) => progress.Report(new(ModelDownloadPhase.Installing, value, total));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Downloading model {ModelId} {Version}, tier {TierId} ({Size} bytes, {Resumed} already downloaded)")]
    private partial void LogDownloadStarted(string modelId, string version, string tierId, long size, long resumed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Download of {FileName} failed, try {Attempt} of {Retries} again in {Seconds} s")]
    private partial void LogRetrying(Exception exception, string fileName, int attempt, int retries, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The resumed {FileName} failed its check; downloading it again from the start")]
    private partial void LogResumedFileDamaged(Exception exception, string fileName);

    [LoggerMessage(Level = LogLevel.Information, Message = "The server can't resume {FileName} (answered {Status}); downloading it from the start")]
    private partial void LogRestarting(string fileName, int status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Downloaded model {ModelId} {Version}")]
    private partial void LogDownloadFinished(string modelId, string version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Download of model {ModelId} {Version} cancelled")]
    private partial void LogDownloadCancelled(string modelId, string version);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Download of model {ModelId} {Version} failed ({Failure})")]
    private partial void LogDownloadFailed(Exception exception, string modelId, string version, ModelDownloadFailure failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't delete the download folder {Directory}")]
    private partial void LogCleanupFailed(Exception exception, string directory);
}
