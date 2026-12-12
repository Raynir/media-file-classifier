using System.Net;
using System.Text;
using System.Text.Json;
using MediaFileClassifier.Infrastructure.AI.Models;
using MediaFileClassifier.Infrastructure.Paths;
using MediaFileClassifier.Testing.Files;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.AI.Models;

/// <summary>
/// Tests for the published model catalogue (E19-S03-T01): a newer published catalogue moves the URL of a file the
/// embedded catalogue already knows by size and hash, and nothing else; <see cref="ModelCatalogUpdater"/> caches it,
/// and the next start picks it up.
/// </summary>
public sealed class PublishedModelCatalogTests : IDisposable
{
    private const string Hash = "00000000000000000000000000000000000000000000000000000000000000aa";
    private const string OtherHash = "00000000000000000000000000000000000000000000000000000000000000bb";
    private const string EmbeddedUrl = "https://huggingface.co/publisher/m/resolve/1111111111111111111111111111111111111111/v.onnx";
    private const string MovedUrl = "https://huggingface.co/publisher/m-moved/resolve/2222222222222222222222222222222222222222/v.onnx";

    private readonly TemporaryFolder temp = new();
    private readonly AppPaths appPaths;

    public PublishedModelCatalogTests()
    {
        appPaths = new AppPaths(temp.Combine("data"));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string CachePath => Path.Combine(appPaths.CacheDirectory, PublishedModelCatalog.CacheFileName);

    public void Dispose() => temp.Dispose();

    [Fact]
    public void Embedded_HasARevision()
    {
        Assert.True(new ModelCatalog().Revision >= 1);
    }

    [Fact]
    public void NewerRevision_MovesTheUrlOfAFileWithTheSameSizeAndHash()
    {
        var catalog = new ModelCatalog(Catalogue(1, EmbeddedUrl), Catalogue(2, MovedUrl), null);

        Assert.Equal(new Uri(MovedUrl), catalog.Entries[0].Default.Files[0].Url);
        Assert.Equal(Hash, catalog.Entries[0].Default.Files[0].Sha256);
        Assert.Equal(2, catalog.Revision);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public void SameOrOlderRevision_IsIgnored(int revision)
    {
        var catalog = new ModelCatalog(Catalogue(1, EmbeddedUrl), Catalogue(revision, MovedUrl), null);

        Assert.Equal(new Uri(EmbeddedUrl), catalog.Entries[0].Default.Files[0].Url);
        Assert.Equal(1, catalog.Revision);
    }

    [Theory]
    [InlineData(10, Hash)]
    [InlineData(20, OtherHash)]
    public void FileWithAnotherSizeOrHash_IsIgnored(long size, string hash)
    {
        var catalog = new ModelCatalog(Catalogue(1, EmbeddedUrl), Catalogue(2, MovedUrl, size, hash), null);

        Assert.Equal(new Uri(EmbeddedUrl), catalog.Entries[0].Default.Files[0].Url);
        Assert.Equal(20, catalog.Entries[0].Default.Files[0].Size);
    }

    [Theory]
    [InlineData("http://huggingface.co/publisher/v.onnx")]
    [InlineData("https://evil.example.com/v.onnx")]
    [InlineData("https://huggingface.co.evil.example.com/v.onnx")]
    [InlineData("https://huggingface.co:8443/v.onnx")]
    [InlineData("https://user@huggingface.co/v.onnx")]
    [InlineData("not a url")]
    public void UrlOffThePublishersHosts_IsIgnored(string url)
    {
        var catalog = new ModelCatalog(Catalogue(1, EmbeddedUrl), Catalogue(2, url), null);

        Assert.Equal(new Uri(EmbeddedUrl), catalog.Entries[0].Default.Files[0].Url);
    }

    [Theory]
    [InlineData("https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/b8ff564a23de421e7144385bfe120fe2bb869932/v.onnx")]
    [InlineData("https://cdn-lfs.huggingface.co/v.onnx")]
    public void UrlOnAPublishersHost_IsAllowed(string url)
    {
        Assert.True(PublishedModelCatalog.IsAllowed(new Uri(url)));
    }

    [Fact]
    public void PublishedModelsAndUnknownMembers_AddNothing_ButStillMoveUrls()
    {
        var published = JsonSerializer.Serialize(new
        {
            revision = 2,
            futureField = "ignored",
            models = new object[]
            {
                new { modelId = "m", tiers = new[] { new { tierId = "standard", files = new[] { new { url = MovedUrl, size = 20, sha256 = Hash.ToUpperInvariant(), extra = true } } } } },
                new { modelId = "new-model", tiers = new[] { new { tierId = "standard", files = new[] { new { url = "https://huggingface.co/x/y.onnx", size = 5, sha256 = OtherHash } } } } },
            },
        });

        var catalog = new ModelCatalog(Catalogue(1, EmbeddedUrl), published, null);

        Assert.Single(catalog.Entries);
        Assert.Equal(new Uri(MovedUrl), catalog.Entries[0].Default.Files[0].Url);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{ "models": [] }""")]
    [InlineData("""{ "revision": "2", "models": [] }""")]
    [InlineData("""{ "revision": 2 }""")]
    [InlineData("[]")]
    public void MalformedPublished_LeavesTheEmbeddedCatalogue(string published)
    {
        var catalog = new ModelCatalog(Catalogue(1, EmbeddedUrl), published, null);

        Assert.Equal(new Uri(EmbeddedUrl), catalog.Entries[0].Default.Files[0].Url);
        Assert.Equal(1, catalog.Revision);
    }

    [Fact]
    public async Task ChangedUrl_IsPickedUpOnTheNextStart()
    {
        // The Done-when of MFC-869: the updater caches the published catalogue, and the next start's catalogue uses it.
        var embedded = new ModelCatalog();
        var file = embedded.Entries[0].Default.Files[0];
        var moved = new Uri("https://huggingface.co/publisher/moved/resolve/3333333333333333333333333333333333333333/" + file.FileName);
        var published = Catalogue(embedded.Revision + 1, moved.ToString(), file.Size, file.Sha256);
        using var handler = new ScriptedHandler(_ => Ok(published));
        using var updater = new ModelCatalogUpdater(appPaths, handler, PublishedModelCatalog.Url, TimeSpan.FromSeconds(30));

        Assert.Equal(file.Url, new ModelCatalog(appPaths, NullLogger<ModelCatalog>.Instance).Entries[0].Default.Files[0].Url);
        updater.Start();
        await updater.Refreshing;
        var nextStart = new ModelCatalog(appPaths, NullLogger<ModelCatalog>.Instance);

        Assert.Equal(PublishedModelCatalog.Url, handler.Requests.Single());
        Assert.Equal(moved, nextStart.Entries[0].Default.Files[0].Url);
        Assert.Equal(embedded.Entries.Count, nextStart.Entries.Count);
    }

    [Fact]
    public async Task Refresh_SameContent_KeepsTheCache()
    {
        var published = Catalogue(2, MovedUrl);
        using var handler = new ScriptedHandler(_ => Ok(published));
        using var updater = CreateUpdater(handler);
        Assert.True(await updater.RefreshAsync(Token));
        var written = File.GetLastWriteTimeUtc(CachePath);
        File.SetLastWriteTimeUtc(CachePath, written.AddHours(-1));

        Assert.True(await updater.RefreshAsync(Token));

        Assert.Equal(written.AddHours(-1), File.GetLastWriteTimeUtc(CachePath));
        Assert.Equal(published, await File.ReadAllTextAsync(CachePath, Token));
    }

    [Fact]
    public async Task Refresh_Failures_KeepTheCachedCatalogue()
    {
        var cached = Catalogue(2, MovedUrl);
        Directory.CreateDirectory(appPaths.CacheDirectory);
        await File.WriteAllTextAsync(CachePath, cached, Token);
        var answers = new Queue<Func<HttpResponseMessage>>(
        [
            () => new HttpResponseMessage(HttpStatusCode.NotFound),
            () => Ok("<html>not a catalogue</html>"),
            () => Ok("""{ "revision": 3, "models": [] }""" + new string(' ', PublishedModelCatalog.MaxSize)),
            () => throw new HttpRequestException("No such host is known."),
            () => throw new TaskCanceledException("Timed out."),
        ]);
        using var handler = new ScriptedHandler(_ => answers.Dequeue()());
        using var updater = CreateUpdater(handler);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.False(await updater.RefreshAsync(Token));
        }

        Assert.Equal(cached, await File.ReadAllTextAsync(CachePath, Token));
        Assert.False(File.Exists(CachePath + ".tmp"));
    }

    [Fact]
    public async Task Refresh_Cancelled_Throws()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        using var handler = new ScriptedHandler(_ => Ok(Catalogue(2, MovedUrl)));
        using var updater = CreateUpdater(handler);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.RefreshAsync(cancellation.Token));
        Assert.False(File.Exists(CachePath));
    }

    [Fact]
    public void UnreadableCache_LeavesTheEmbeddedCatalogue()
    {
        Directory.CreateDirectory(CachePath);

        var catalog = new ModelCatalog(appPaths, NullLogger<ModelCatalog>.Instance);

        Assert.Equal(new ModelCatalog().Entries[0].Default.Files[0].Url, catalog.Entries[0].Default.Files[0].Url);
    }

    private static string Catalogue(int revision, string url, long size = 20, string hash = Hash) =>
        $$"""
        {
          "revision": {{revision}},
          "models": [
            {
              "modelId": "m", "version": "1", "displayName": "M", "purpose": "Embedding", "license": "MIT",
              "licenseUrl": "https://example.com/license", "source": "https://example.com/m", "defaultTier": "standard",
              "tiers": [
                {
                  "tierId": "standard", "displayName": "Standard",
                  "files": [ { "role": "vision", "fileName": "v.onnx", "url": "{{url}}", "size": {{size}}, "sha256": "{{hash}}" } ]
                }
              ]
            }
          ]
        }
        """;

    private static HttpResponseMessage Ok(string content) => new(HttpStatusCode.OK) { Content = new StringContent(content, Encoding.UTF8, "text/plain") };

    private ModelCatalogUpdater CreateUpdater(HttpMessageHandler handler) => new(appPaths, handler, PublishedModelCatalog.Url, TimeSpan.FromSeconds(30));

    /// <summary>
    /// Answers each request with a function and records the URLs; it's owned by the updater's HTTP client.
    /// </summary>
    private sealed class ScriptedHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request.RequestUri!);
            return Task.FromResult(answer(request));
        }
    }
}
