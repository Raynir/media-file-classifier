using MediaFileClassifier.Infrastructure.Abstractions.Sidecars;
using MediaFileClassifier.Infrastructure.Media.Sidecars;
using MediaFileClassifier.Testing.Files;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Media.Sidecars;

/// <summary>
/// Tests for <see cref="XmpSidecarReader"/> on real files.
/// </summary>
public sealed class XmpSidecarReaderTests : IDisposable
{
    private const string Head =
        """
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description xmlns:dc="http://purl.org/dc/elements/1.1/"
        """;

    private const string Tail = "</rdf:Description></rdf:RDF></x:xmpmeta>";

    private readonly TemporaryFolder folder = new();
    private readonly string media;
    private readonly string sidecar;

    public XmpSidecarReaderTests()
    {
        media = folder.Combine("photo.jpg");
        sidecar = folder.Combine("photo.jpg.xmp");
        File.WriteAllText(media, "picture");
    }

    public void Dispose() => folder.Dispose();

    [Theory]
    [InlineData(ToolSidecars.Darktable)]
    [InlineData(ToolSidecars.DigiKam)]
    [InlineData(ToolSidecars.Lightroom)]
    public async Task Read_AToolsSidecar_HasWhatTheWriterWouldKeep(string content)
    {
        File.WriteAllText(sidecar, content);

        var result = await ReadAsync();

        Assert.Equal((SidecarReadStatus.Read, sidecar), (result.Status, result.Path));
        Assert.NotEmpty(result.Keywords);
        Assert.Equal(SidecarWriteResult.Unchanged, await WriteBackAsync(result));
        Assert.Equal(content, File.ReadAllText(sidecar));
    }

    [Theory]
    [InlineData("><dc:title><rdf:Alt><rdf:li xml:lang=\"de\">Hafen</rdf:li><rdf:li xml:lang=\"x-default\">Harbor</rdf:li></rdf:Alt></dc:title>", "Harbor")]
    [InlineData("><dc:title><rdf:Alt><rdf:li xml:lang=\"de\">Hafen</rdf:li><rdf:li xml:lang=\"fr\">Port</rdf:li></rdf:Alt></dc:title>", "Hafen")]
    [InlineData("><dc:title><rdf:Alt/></dc:title>", null)]
    [InlineData("><dc:title>Harbor</dc:title>", "Harbor")]
    [InlineData(" dc:title=\"Harbor\">", "Harbor")]
    [InlineData("><dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\"> </rdf:li></rdf:Alt></dc:title>", null)]
    public async Task Read_TheShapesOfAText(string body, string? expected)
    {
        File.WriteAllText(sidecar, Head + body + Tail);

        Assert.Equal(expected, (await ReadAsync()).Title);
    }

    [Theory]
    [InlineData("><dc:subject><rdf:Seq><rdf:li>sea</rdf:li><rdf:li> </rdf:li><rdf:li>Sea</rdf:li><rdf:li>sky</rdf:li></rdf:Seq></dc:subject>", "sea|sky")]
    [InlineData("><dc:subject>sea</dc:subject>", "sea")]
    [InlineData(" dc:subject=\"sea\">", "sea")]
    [InlineData("><dc:subject><rdf:Bag/></dc:subject>", "")]
    [InlineData(">", "")]
    public async Task Read_TheShapesOfKeywords(string body, string expected)
    {
        File.WriteAllText(sidecar, Head + body + Tail);

        Assert.Equal(expected, string.Join('|', (await ReadAsync()).Keywords));
    }

    [Fact]
    public async Task Read_BothNamingForms_TakesTheFullNameOnly()
    {
        File.WriteAllText(sidecar, Head + "><dc:subject>full</dc:subject>" + Tail);
        File.WriteAllText(folder.Combine("photo.xmp"), Head + "><dc:subject>base</dc:subject>" + Tail);

        Assert.Equal(["full"], (await ReadAsync()).Keywords);

        File.Delete(sidecar);
        var result = await ReadAsync();
        Assert.Equal(["base"], result.Keywords);
        Assert.Equal(folder.Combine("photo.xmp"), result.Path);
    }

    [Fact]
    public async Task Read_NoSidecar_IsNotFound() =>
        Assert.Equal(new SidecarReadResult(SidecarReadStatus.NotFound, null).Status, (await ReadAsync()).Status);

    [Theory]
    [InlineData("")]
    [InlineData("not xml")]
    [InlineData("<html/>")]
    [InlineData(Head + "><dc:subject><rdf:li>loose</rdf:li></dc:subject>" + Tail)]
    [InlineData("<!DOCTYPE x [<!ENTITY a \"b\">]><x>&a;</x>")]
    public async Task Read_ABrokenSidecar_IsDamaged(string content)
    {
        File.WriteAllText(sidecar, content);

        var result = await ReadAsync();

        Assert.Equal(SidecarReadStatus.Damaged, result.Status);
        Assert.Empty(result.Keywords);
    }

    [Fact]
    public async Task Read_ASidecarBeingWritten_IsInUse()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows locks open files.");
        using var other = new FileStream(sidecar, FileMode.Create, FileAccess.Write, FileShare.Read);

        Assert.Equal(SidecarReadStatus.InUse, (await ReadAsync()).Status);
    }

    private Task<SidecarReadResult> ReadAsync() =>
        new XmpSidecarReader(new SidecarLocator(), NullLogger<XmpSidecarReader>.Instance).ReadAsync(media, TestContext.Current.CancellationToken);

    private Task<SidecarWriteResult> WriteBackAsync(SidecarReadResult read) =>
        new XmpSidecarWriter(new SidecarLocator(), NullLogger<XmpSidecarWriter>.Instance).WriteAsync(
            media,
            new SidecarUpdate
            {
                Title = read.Title is null ? SidecarText.Keep : SidecarText.Set(read.Title),
                Description = read.Description is null ? SidecarText.Keep : SidecarText.Set(read.Description),
                Tags = [.. read.Keywords.Select(Domain.Metadata.TagName.From)],
            },
            TestContext.Current.CancellationToken);
}
