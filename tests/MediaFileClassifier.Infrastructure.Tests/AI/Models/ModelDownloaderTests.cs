#pragma warning disable RS0030 // wall-clock reads in test data or the real clock for the code under test, MFC-1137
using System.Net;
using System.Security.Cryptography;
using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Infrastructure.AI.Models;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Timing;

namespace MediaFileClassifier.Infrastructure.Tests.AI.Models;

/// <summary>
/// Tests for <see cref="ModelDownloader"/>: a good download is installed; a damaged, truncated, failed or cancelled one
/// installs nothing; an interrupted one keeps its bytes and resumes with a range request (E19-S03-T02), and a corrupted
/// one is rejected and deleted.
/// </summary>
public sealed class ModelDownloaderTests : IDisposable
{
    private readonly TemporaryFolder temp = new();
    private readonly ModelStore store;
    private readonly FakeHandler handler = new();
    private readonly byte[] vision = RandomNumberGenerator.GetBytes(3 * 1024 * 1024 + 17);
    private readonly byte[] text = RandomNumberGenerator.GetBytes(1024 * 1024);
    private readonly ModelCatalogEntry entry;
    private long? freeSpace;

    public ModelDownloaderTests()
    {
        store = new ModelStore(temp.Combine("models"), TimeProvider.System);
        entry = new ModelCatalogEntry(
            "siglip2",
            "1",
            "SigLIP 2",
            ModelPurpose.Embedding,
            "Apache-2.0",
            new Uri("https://example.com/license"),
            new Uri("https://example.com/siglip2"),
            "standard",
            [new ModelTier("standard", "Standard", [File("vision", vision), File("text", text)])]);
        handler.Serve(entry.Default.Files[0].Url, vision);
        handler.Serve(entry.Default.Files[1].Url, text);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string DownloadsDirectory => Path.Combine(store.RootDirectory, ModelDownloader.DownloadsFolderName);

    private string TierFolder => Path.Combine(DownloadsDirectory, "siglip2", "1", "standard");

    private string VisionPartial => Path.Combine(TierFolder, "vision.onnx");

    private string TextPartial => Path.Combine(TierFolder, "text.onnx");

    public void Dispose()
    {
        store.Dispose();
        handler.Dispose();
        temp.Dispose();
    }

    [Fact]
    public async Task Download_GoodFiles_AreInstalledWithProgress()
    {
        var reports = new List<ModelDownloadProgress>();
        using var downloader = CreateDownloader();

        var model = await downloader.DownloadAsync(entry, "standard", new SyncProgress(reports.Add), Token);

        Assert.Equal(SHA256.HashData(vision), SHA256.HashData(System.IO.File.ReadAllBytes(model.GetFilePaths()["vision"])));
        Assert.Equal(text.Length, new FileInfo(model.GetFilePaths()["text"]).Length);
        Assert.Equal("Apache-2.0", model.License);
        Assert.Equal("https://example.com/siglip2", model.Source);
        Assert.Equivalent(model, await store.FindAsync("siglip2", "1", "standard", Token));
        Assert.Empty(await store.VerifyAsync("siglip2", "1", "standard", Token));
        Assert.Equal(new ModelDownloadProgress(ModelDownloadPhase.Downloading, entry.Default.Size, entry.Default.Size), reports.Last(report => report.Phase == ModelDownloadPhase.Downloading));
        Assert.Contains(reports, report => report.Phase == ModelDownloadPhase.Installing);
        AssertNoDownloadsLeft();
    }

    [Fact]
    public async Task Download_CorruptedFile_IsRejected()
    {
        var corrupted = (byte[])text.Clone();
        corrupted[^1] ^= 0xFF;
        handler.Serve(entry.Default.Files[1].Url, corrupted);
        using var downloader = CreateDownloader();

        var error = await Assert.ThrowsAsync<ModelDownloadException>(() => downloader.DownloadAsync(entry, "standard", null, Token));

        Assert.Equal(ModelDownloadFailure.HashMismatch, error.Failure);
        Assert.Contains("SHA-256", error.Message, StringComparison.Ordinal);
        await AssertNotInstalledAsync();
        Assert.False(System.IO.File.Exists(TextPartial), "The damaged file was kept.");
        Assert.Equal(vision.Length, new FileInfo(VisionPartial).Length);
    }

    [Fact]
    public async Task Download_ServerAnnouncesTheWrongLength_IsRejected()
    {
        handler.Serve(entry.Default.Files[0].Url, vision[..(vision.Length / 2)]);
        using var downloader = CreateDownloader();

        var error = await Assert.ThrowsAsync<ModelDownloadException>(() => downloader.DownloadAsync(entry, "standard", null, Token));

        Assert.Equal(ModelDownloadFailure.HashMismatch, error.Failure);
        await AssertNotInstalledAsync();
        Assert.False(System.IO.File.Exists(VisionPartial));
    }

    [Fact]
    public async Task Download_BodyEndsEarly_ResumesTheRest()
    {
        var url = entry.Default.Files[0].Url;
        handler.Serve(url, vision);
        var serve = handler.Responses[url];
        var first = true;
        handler.Answer(url, request =>
        {
            if (!first)
            {
                return serve(request);
            }

            // A response without a length whose body ends halfway, e.g. a proxy that dropped the connection.
            first = false;
            var body = new StreamContent(new MemoryStream(vision[..(vision.Length / 2)]));
            body.Headers.ContentLength = null;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = body };
        });
        using var downloader = CreateDownloader();

        await downloader.DownloadAsync(entry, "standard", null, Token);

        Assert.Equal([null, vision.Length / 2, null], handler.RangeStarts);
        await AssertInstalledAsync();
    }

    [Fact]
    public async Task Download_LongerFile_IsRejected()
    {
        handler.Serve(entry.Default.Files[1].Url, [.. text, 1, 2, 3], sendsLength: false);
        using var downloader = CreateDownloader();

        var error = await Assert.ThrowsAsync<ModelDownloadException>(() => downloader.DownloadAsync(entry, "standard", null, Token));

        Assert.Equal(ModelDownloadFailure.HashMismatch, error.Failure);
        await AssertNotInstalledAsync();
        Assert.False(System.IO.File.Exists(TextPartial));
    }

    [Fact]
    public async Task Download_Cancelled_KeepsWhatArrived()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        handler.Serve(entry.Default.Files[1].Url, text, onRead: cancellation.Cancel);
        using var downloader = CreateDownloader();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => downloader.DownloadAsync(entry, "standard", null, cancellation.Token));

        await AssertNotInstalledAsync();
        Assert.Equal(vision.Length, new FileInfo(VisionPartial).Length);
        Assert.InRange(new FileInfo(TextPartial).Length, 1, text.Length - 1);
    }

    [Fact]
    public async Task Download_ServerError_IsANetworkFailure()
    {
        handler.Fail(entry.Default.Files[1].Url, HttpStatusCode.NotFound);
        using var downloader = CreateDownloader();

        var error = await Assert.ThrowsAsync<ModelDownloadException>(() => downloader.DownloadAsync(entry, "standard", null, Token));

        Assert.Equal(ModelDownloadFailure.Network, error.Failure);
        Assert.Contains("404", error.Message, StringComparison.Ordinal);
        Assert.Equal(1 + 4, handler.Requests);
        await AssertNotInstalledAsync();
    }

    [Fact]
    public async Task Download_ConnectionKeepsDropping_FailsAfterThreeRetries_EachResuming()
    {
        handler.Serve(entry.Default.Files[0].Url, vision, onRead: () => throw new HttpIOException(HttpRequestError.ResponseEnded, "The connection was closed."));
        using var downloader = CreateDownloader();

        var error = await Assert.ThrowsAsync<ModelDownloadException>(() => downloader.DownloadAsync(entry, "standard", null, Token));

        Assert.Equal(ModelDownloadFailure.Network, error.Failure);
        Assert.Equal([null, 64 * 1024, 2 * 64 * 1024, 3 * 64 * 1024], handler.RangeStarts);
        Assert.Equal(4 * 64 * 1024, new FileInfo(VisionPartial).Length);
        await AssertNotInstalledAsync();
    }

    [Fact]
    public async Task Download_Unreachable_IsANetworkFailure()
    {
        handler.Throw(entry.Default.Files[0].Url, new HttpRequestException("No such host is known."));
        using var downloader = CreateDownloader();

        var error = await Assert.ThrowsAsync<ModelDownloadException>(() => downloader.DownloadAsync(entry, "standard", null, Token));

        Assert.Equal(ModelDownloadFailure.Network, error.Failure);
        await AssertNotInstalledAsync();
    }

    [Fact]
    public async Task Download_Stalls_IsANetworkFailure()
    {
        handler.Serve(entry.Default.Files[0].Url, vision, stall: true);
        using var downloader = CreateDownloader(TimeSpan.FromMilliseconds(200));

        var error = await Assert.ThrowsAsync<ModelDownloadException>(() => downloader.DownloadAsync(entry, "standard", null, Token));

        Assert.Equal(ModelDownloadFailure.Network, error.Failure);
        Assert.Contains("nothing arrived", error.Message, StringComparison.Ordinal);
        await AssertNotInstalledAsync();
    }

    [Fact]
    public async Task Download_NotEnoughSpace_FailsBeforeDownloading()
    {
        freeSpace = entry.Default.Size;
        using var downloader = CreateDownloader();

        var error = await Assert.ThrowsAsync<ModelDownloadException>(() => downloader.DownloadAsync(entry, "standard", null, Token));

        Assert.Equal(ModelDownloadFailure.DiskFull, error.Failure);
        Assert.Equal(0, handler.Requests);
        await AssertNotInstalledAsync();
        AssertNoDownloadsLeft();
    }

    [Fact]
    public async Task Download_DiskFillsUp_IsADiskFullFailure()
    {
        handler.Serve(entry.Default.Files[1].Url, text, onRead: () => throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070070)));
        using var downloader = CreateDownloader();

        var error = await Assert.ThrowsAsync<ModelDownloadException>(() => downloader.DownloadAsync(entry, "standard", null, Token));

        Assert.Equal(ModelDownloadFailure.DiskFull, error.Failure);
        await AssertNotInstalledAsync();
    }

    [Fact]
    public async Task Download_AlreadyInstalled_IsRejectedWithoutDownloading()
    {
        using var downloader = CreateDownloader();
        await downloader.DownloadAsync(entry, "standard", null, Token);
        var requests = handler.Requests;

        var error = await Assert.ThrowsAsync<ModelDownloadException>(() => downloader.DownloadAsync(entry, "standard", null, Token));

        Assert.Equal(ModelDownloadFailure.Install, error.Failure);
        Assert.Equal(requests, handler.Requests);
        Assert.NotNull(await store.FindAsync("siglip2", "1", "standard", Token));
    }

    [Fact]
    public async Task Download_DeletesAbandonedDownloadsButNotRecentOnes()
    {
        var abandoned = Path.Combine(DownloadsDirectory, "abandoned");
        var recent = Path.Combine(DownloadsDirectory, "recent");
        Directory.CreateDirectory(abandoned);
        Directory.CreateDirectory(recent);
        var oldFile = Path.Combine(abandoned, "vision.onnx");
        await System.IO.File.WriteAllBytesAsync(oldFile, [1, 2, 3], Token);
        System.IO.File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddDays(-8));
        await System.IO.File.WriteAllBytesAsync(Path.Combine(recent, "vision.onnx"), [1, 2, 3], Token);
        System.IO.File.SetLastWriteTimeUtc(Path.Combine(recent, "vision.onnx"), DateTime.UtcNow.AddDays(-6));
        var abandonedTier = Path.Combine(DownloadsDirectory, "other", "2", "standard");
        Directory.CreateDirectory(abandonedTier);
        await System.IO.File.WriteAllBytesAsync(Path.Combine(abandonedTier, "a.onnx"), [1], Token);
        System.IO.File.SetLastWriteTimeUtc(Path.Combine(abandonedTier, "a.onnx"), DateTime.UtcNow.AddDays(-8));
        var empty = Path.Combine(DownloadsDirectory, "empty", "1", "standard");
        Directory.CreateDirectory(empty);
        using var downloader = CreateDownloader();

        await downloader.DownloadAsync(entry, "standard", null, Token);

        Assert.False(Directory.Exists(abandoned));
        Assert.True(Directory.Exists(recent));
        Assert.False(Directory.Exists(Path.Combine(DownloadsDirectory, "empty")));
        Assert.False(Directory.Exists(Path.Combine(DownloadsDirectory, "empty", "1")));
        Assert.False(Directory.Exists(Path.Combine(DownloadsDirectory, "siglip2")), "The finished download's folders were kept.");
    }

    [Fact]
    public async Task Download_StoreCantBeWritten_IsAnInstallFailure()
    {
        using var failing = new FailingImportStore(store, new UnauthorizedAccessException("Access to the path is denied."));
        using var downloader = new ModelDownloader(failing, handler, TimeSpan.FromSeconds(30), _ => null);

        var error = await Assert.ThrowsAsync<ModelDownloadException>(() => downloader.DownloadAsync(entry, "standard", null, Token));

        Assert.Equal(ModelDownloadFailure.Install, error.Failure);
        await AssertNotInstalledAsync();
        Assert.Equal(text.Length, new FileInfo(TextPartial).Length);
    }

    [Fact]
    public async Task Download_ConnectionDropsOnce_ResumesWithARangeRequest()
    {
        var drops = 1;
        handler.Serve(entry.Default.Files[0].Url, vision, onRead: () =>
        {
            if (drops-- > 0)
            {
                throw new HttpIOException(HttpRequestError.ResponseEnded, "The connection was closed.");
            }
        });
        var reports = new List<ModelDownloadProgress>();
        using var downloader = CreateDownloader();

        await downloader.DownloadAsync(entry, "standard", new SyncProgress(reports.Add), Token);

        Assert.Equal([null, 64 * 1024, null], handler.RangeStarts);
        await AssertInstalledAsync();
        Assert.Contains(reports, report => report.Phase == ModelDownloadPhase.Downloading && report.BytesDone == 64 * 1024);
    }

    [Fact]
    public async Task Download_InterruptedByARestart_ResumesInTheNextDownloader()
    {
        using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token))
        {
            handler.Serve(entry.Default.Files[1].Url, text, onRead: cancellation.Cancel);
            using var first = CreateDownloader();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.DownloadAsync(entry, "standard", null, cancellation.Token));
        }

        var kept = new FileInfo(TextPartial).Length;
        handler.RangeStarts.Clear();
        handler.Serve(entry.Default.Files[1].Url, text);
        using var second = CreateDownloader();

        await second.DownloadAsync(entry, "standard", null, Token);

        Assert.Equal([kept], handler.RangeStarts);
        await AssertInstalledAsync();
    }

    [Theory]
    [InlineData(RangeSupport.Ignored, new long[] { 64 * 1024 })]
    [InlineData(RangeSupport.NotSatisfiable, new long[] { 64 * 1024, -1 })]
    [InlineData(RangeSupport.WrongRange, new long[] { 64 * 1024, -1 })]
    public async Task Download_ServerCantResume_DownloadsTheFileAgain(RangeSupport ranges, long[] expectedStarts)
    {
        await WritePartialAsync(TextPartial, text[..(64 * 1024)]);
        handler.Serve(entry.Default.Files[1].Url, text, ranges: ranges);
        using var downloader = CreateDownloader();

        await downloader.DownloadAsync(entry, "standard", null, Token);

        Assert.Equal(expectedStarts.Select(start => start < 0 ? (long?)null : start), handler.RangeStarts.Skip(1));
        await AssertInstalledAsync();
    }

    [Fact]
    public async Task Download_DamagedPartialFile_IsDownloadedAgainFromTheStart()
    {
        var damaged = text[..(64 * 1024)];
        damaged[100] ^= 0xFF;
        await WritePartialAsync(TextPartial, damaged);
        using var downloader = CreateDownloader();

        await downloader.DownloadAsync(entry, "standard", null, Token);

        Assert.Equal([null, 64 * 1024, null], handler.RangeStarts);
        await AssertInstalledAsync();
    }

    [Fact]
    public async Task Download_DamagedPartialFile_AndADamagedServerFile_IsRejectedAndDeleted()
    {
        var corrupted = (byte[])text.Clone();
        corrupted[^1] ^= 0xFF;
        await WritePartialAsync(TextPartial, corrupted[..(64 * 1024)]);
        handler.Serve(entry.Default.Files[1].Url, corrupted);
        using var downloader = CreateDownloader();

        var error = await Assert.ThrowsAsync<ModelDownloadException>(() => downloader.DownloadAsync(entry, "standard", null, Token));

        Assert.Equal(ModelDownloadFailure.HashMismatch, error.Failure);
        Assert.Equal([null, 64 * 1024, null], handler.RangeStarts);
        Assert.False(System.IO.File.Exists(TextPartial));
        await AssertNotInstalledAsync();
    }

    [Fact]
    public async Task Download_ServerErrorOnAResumedFile_KeepsThePartialFile()
    {
        await WritePartialAsync(TextPartial, text[..(64 * 1024)]);
        handler.Fail(entry.Default.Files[1].Url, HttpStatusCode.ServiceUnavailable);
        using var downloader = CreateDownloader();

        var error = await Assert.ThrowsAsync<ModelDownloadException>(() => downloader.DownloadAsync(entry, "standard", null, Token));

        Assert.Equal(ModelDownloadFailure.Network, error.Failure);
        Assert.Equal(64 * 1024, new FileInfo(TextPartial).Length);
    }

    [Fact]
    public async Task Download_EntryWithABadFolderName_FailsAndReleasesTheGate()
    {
        var bad = entry with { Version = "a/../.." };
        using var downloader = CreateDownloader();

        await Assert.ThrowsAsync<ModelDownloadException>(() => downloader.DownloadAsync(bad, "standard", null, Token));
        await downloader.DownloadAsync(entry, "standard", null, Token);

        await AssertInstalledAsync();
    }

    [Fact]
    public async Task Download_CompleteFileFromAnEarlierTry_IsNotDownloadedAgain()
    {
        await WritePartialAsync(VisionPartial, vision);
        using var downloader = CreateDownloader();

        await downloader.DownloadAsync(entry, "standard", null, Token);

        Assert.Equal(1, handler.Requests);
        await AssertInstalledAsync();
    }

    [Fact]
    public async Task Download_PartialFileLongerThanTheCatalogue_IsDownloadedAgain()
    {
        await WritePartialAsync(VisionPartial, [.. vision, 1]);
        using var downloader = CreateDownloader();

        await downloader.DownloadAsync(entry, "standard", null, Token);

        Assert.Equal([null, null], handler.RangeStarts);
        await AssertInstalledAsync();
    }

    [Fact]
    public async Task Download_FreeSpaceCheck_CountsTheBytesAlreadyDownloaded()
    {
        await WritePartialAsync(TextPartial, text);
        freeSpace = vision.Length + (100L * 1024 * 1024) + 1;
        using var downloader = CreateDownloader();

        await downloader.DownloadAsync(entry, "standard", null, Token);

        await AssertInstalledAsync();
    }

    private static async Task WritePartialAsync(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await System.IO.File.WriteAllBytesAsync(path, content, Token);
    }

    private static ModelCatalogFile File(string role, byte[] content) =>
        new(role, $"{role}.onnx", new Uri($"https://example.com/{role}.onnx"), content.Length, Convert.ToHexStringLower(SHA256.HashData(content)));

    private ModelDownloader CreateDownloader(TimeSpan? stallTimeout = null) =>
        new(store, handler, stallTimeout ?? TimeSpan.FromSeconds(30), _ => freeSpace, retryDelay: TimeSpan.Zero);

    private async Task AssertInstalledAsync()
    {
        var model = await store.FindAsync("siglip2", "1", "standard", Token);
        Assert.NotNull(model);
        Assert.Equal(SHA256.HashData(vision), SHA256.HashData(System.IO.File.ReadAllBytes(model.GetFilePaths()["vision"])));
        Assert.Equal(SHA256.HashData(text), SHA256.HashData(System.IO.File.ReadAllBytes(model.GetFilePaths()["text"])));
        Assert.Empty(await store.VerifyAsync("siglip2", "1", "standard", Token));
        AssertNoDownloadsLeft();
    }

    private async Task AssertNotInstalledAsync()
    {
        Assert.Null(await store.FindAsync("siglip2", "1", "standard", Token));
        Assert.Empty(await store.GetInstalledAsync(Token));
    }

    private void AssertNoDownloadsLeft() =>
        Assert.True(!Directory.Exists(DownloadsDirectory) || !Directory.EnumerateFileSystemEntries(DownloadsDirectory).Any(), "A download left files behind.");

    /// <summary>
    /// A model store whose import fails, e.g. because its folder can't be written.
    /// </summary>
    private sealed class FailingImportStore(ModelStore inner, Exception failure) : IModelStore, IDisposable
    {
        public event EventHandler? ModelsChanged
        {
            add => inner.ModelsChanged += value;
            remove => inner.ModelsChanged -= value;
        }

        public string RootDirectory => inner.RootDirectory;

        public Task<IReadOnlyList<InstalledModel>> GetInstalledAsync(CancellationToken cancellationToken) => inner.GetInstalledAsync(cancellationToken);

        public Task<InstalledModel?> FindAsync(string modelId, string version, string tierId, CancellationToken cancellationToken) => inner.FindAsync(modelId, version, tierId, cancellationToken);

        public Task<IReadOnlyList<InstalledModel>> FindTiersAsync(string modelId, string version, CancellationToken cancellationToken) => inner.FindTiersAsync(modelId, version, cancellationToken);

        public Task<InstalledModel> ImportAsync(ModelImportRequest request, IProgress<long>? progress, CancellationToken cancellationToken) => throw failure;

        public Task<IReadOnlyList<string>> VerifyAsync(string modelId, string version, string tierId, CancellationToken cancellationToken) => inner.VerifyAsync(modelId, version, tierId, cancellationToken);

        public Task RecordUsageAsync(string modelId, string version, string contentHash, string libraryPath, CancellationToken cancellationToken) =>
            inner.RecordUsageAsync(modelId, version, contentHash, libraryPath, cancellationToken);

        public Task<IReadOnlyList<string>> GetUsingLibrariesAsync(string modelId, string version, string tierId, CancellationToken cancellationToken) =>
            inner.GetUsingLibrariesAsync(modelId, version, tierId, cancellationToken);

        public Task<ModelDeletionResult> DeleteAsync(string modelId, string version, string tierId, bool confirmed, CancellationToken cancellationToken) =>
            inner.DeleteAsync(modelId, version, tierId, confirmed, cancellationToken);

        public void Dispose()
        {
        }
    }

    private sealed class SyncProgress(Action<ModelDownloadProgress> report) : IProgress<ModelDownloadProgress>
    {
        public void Report(ModelDownloadProgress value) => report(value);
    }

    /// <summary>
    /// Serves fixed responses by URL, answering range requests like a server with range support unless told otherwise,
    /// and records where each request asked to start.
    /// </summary>
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Dictionary<Uri, Func<HttpRequestMessage, HttpResponseMessage>> responses = [];
        private int requests;

        public int Requests => requests;

        public List<long?> RangeStarts { get; } = [];

        public IReadOnlyDictionary<Uri, Func<HttpRequestMessage, HttpResponseMessage>> Responses => responses;

        public void Serve(Uri url, byte[] content, bool sendsLength = true, Action? onRead = null, bool stall = false, RangeSupport ranges = RangeSupport.Supported) =>
            responses[url] = request =>
            {
                var from = request.Headers.Range?.Ranges.Single().From;
                if (from is { } start && ranges == RangeSupport.NotSatisfiable)
                {
                    return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
                }

                var partial = from is not null && ranges is RangeSupport.Supported or RangeSupport.WrongRange;
                var offset = partial ? (int)from!.Value + (ranges == RangeSupport.WrongRange ? 1 : 0) : 0;
                var body = new StreamContent(new ServedStream(content[Math.Min(offset, content.Length)..], onRead, stall));
                if (sendsLength)
                {
                    body.Headers.ContentLength = content.Length - Math.Min(offset, content.Length);
                }

                if (partial)
                {
                    body.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(offset, content.Length - 1, content.Length);
                }

                return new HttpResponseMessage(partial ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = body };
            };

        public void Answer(Uri url, Func<HttpRequestMessage, HttpResponseMessage> answer) => responses[url] = answer;

        public void Fail(Uri url, HttpStatusCode status) => responses[url] = _ => new HttpResponseMessage(status);

        public void Throw(Uri url, Exception exception) => responses[url] = _ => throw exception;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref requests);
            lock (RangeStarts)
            {
                RangeStarts.Add(request.Headers.Range?.Ranges.Single().From);
            }

            return Task.FromResult(responses[request.RequestUri!](request));
        }
    }

    /// <summary>
    /// How the fake server answers a range request.
    /// </summary>
    public enum RangeSupport
    {
        /// <summary>206 with the rest of the file.</summary>
        Supported,

        /// <summary>200 with the whole file, like a server without range support.</summary>
        Ignored,

        /// <summary>416 Range Not Satisfiable.</summary>
        NotSatisfiable,

        /// <summary>206 starting one byte later than asked.</summary>
        WrongRange,
    }

    /// <summary>
    /// A response body that can run an action on its second read (after some bytes arrived) or stop sending.
    /// </summary>
    private sealed class ServedStream(byte[] content, Action? onRead, bool stall) : MemoryStream(content, writable: false)
    {
        private int reads;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (++reads == 2)
            {
                onRead?.Invoke();
                if (stall)
                {
                    await TestWait.NeverAsync(cancellationToken);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            return await base.ReadAsync(buffer[..Math.Min(buffer.Length, 64 * 1024)], cancellationToken);
        }
    }
}
