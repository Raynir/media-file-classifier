using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Sidecars;
using MediaFileClassifier.Infrastructure.Media;
using MediaFileClassifier.Infrastructure.Media.Sidecars;
using MediaFileClassifier.Testing.Files;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Media.Sidecars;

/// <summary>
/// Tests for <see cref="XmpSidecarWriter"/> on real files.
/// </summary>
public sealed class XmpSidecarWriterTests : IDisposable
{
    private static readonly SidecarUpdate Update = new()
    {
        Title = SidecarText.Set("New title"),
        Tags = [TagName.From("sunset")],
    };

    private readonly TemporaryFolder folder = new();
    private readonly string media;
    private readonly string sidecar;

    public XmpSidecarWriterTests()
    {
        media = folder.Combine("photo.jpg");
        sidecar = folder.Combine("photo.jpg.xmp");
        File.WriteAllText(media, "picture");
    }

    public void Dispose() => folder.Dispose();

    [Theory]
    [InlineData(ToolSidecars.Darktable, "\n")]
    [InlineData(ToolSidecars.Darktable, "\r\n")]
    [InlineData(ToolSidecars.DigiKam, "\n")]
    [InlineData(ToolSidecars.Lightroom, "\n")]
    [InlineData(ToolSidecars.Lightroom, "\r\n")]
    public async Task WriteAsync_SidecarOfAnotherTool_KeepsEverythingElse(string source, string lineEnd)
    {
        var original = source.ReplaceLineEndings(lineEnd);
        File.WriteAllText(sidecar, original);

        Assert.Equal(SidecarWriteResult.Written, await WriteAsync());

        // Every old line is still there, in order, apart from the replaced title and how empty elements and the declaration are spelled.
        var written = File.ReadAllText(sidecar);
        var lines = Lines(written);
        var position = 0;
        foreach (var line in Lines(original).Where(line => !line.Contains("Old title", StringComparison.Ordinal)))
        {
            var found = lines.IndexOf(line, position);
            Assert.True(found >= 0, $"Missing: {line}");
            position = found + 1;
        }

        Assert.Contains(">New title<", written, StringComparison.Ordinal);
        Assert.Contains(">sunset<", written, StringComparison.Ordinal);
        Assert.Equal(lineEnd == "\r\n", written.Contains("\r\n", StringComparison.Ordinal));
        Assert.Equal(source.StartsWith("<?xml ", StringComparison.Ordinal), written.StartsWith("<?xml ", StringComparison.Ordinal));
        AssertOnlyTheseFiles("photo.jpg", "photo.jpg.xmp");

        List<string> Lines(string text) =>
            [.. text.Split(lineEnd).Select(line => line.Replace(" />", "/>", StringComparison.Ordinal).Replace("\"UTF-8\"", "\"utf-8\"", StringComparison.Ordinal))];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteAsync_ByteOrderMark_StaysAsItWas(bool mark)
    {
        File.WriteAllText(sidecar, ToolSidecars.DigiKam, new UTF8Encoding(mark));

        Assert.Equal(SidecarWriteResult.Written, await WriteAsync());

        Assert.Equal(mark, File.ReadAllBytes(sidecar).AsSpan().StartsWith(Encoding.UTF8.Preamble));
    }

    [Fact]
    public async Task WriteAsync_NoSidecar_CreatesOneNamedAfterTheFile_AndLeavesTheMediaFile()
    {
        var before = File.GetLastWriteTimeUtc(media);

        Assert.Equal(SidecarWriteResult.Written, await WriteAsync());
        Assert.Equal(SidecarWriteResult.Unchanged, await WriteAsync());

        AssertOnlyTheseFiles("photo.jpg", "photo.jpg.xmp");
        Assert.Contains(XDocument.Load(sidecar).Descendants(), element => element.Value == "New title");
        Assert.Equal(("picture", before), (File.ReadAllText(media), File.GetLastWriteTimeUtc(media)));
    }

    [Fact]
    public async Task WriteAsync_BaseNameSidecar_IsUpdatedInPlace()
    {
        File.WriteAllText(folder.Combine("photo.xmp"), ToolSidecars.Lightroom);

        Assert.Equal(SidecarWriteResult.Written, await WriteAsync());

        AssertOnlyTheseFiles("photo.jpg", "photo.xmp");
    }

    [Fact]
    public async Task WriteAsync_SharedBaseNameSidecar_IsLeftAlone()
    {
        File.WriteAllText(folder.Combine("photo.cr2"), "raw");
        File.WriteAllText(folder.Combine("photo.xmp"), ToolSidecars.Lightroom);

        Assert.Equal(SidecarWriteResult.Written, await WriteAsync());

        Assert.Equal(ToolSidecars.Lightroom, File.ReadAllText(folder.Combine("photo.xmp")));
        Assert.DoesNotContain("holiday", File.ReadAllText(sidecar), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriteAsync_NothingToWrite_CreatesNoFile()
    {
        var result = await WriteAsync(update: new SidecarUpdate { Title = SidecarText.Clear, RemovedTags = [TagName.From("x")] });

        Assert.Equal(SidecarWriteResult.Unchanged, result);
        AssertOnlyTheseFiles("photo.jpg");
    }

    [Fact]
    public async Task WriteAsync_MediaFileGone_CreatesNoFile()
    {
        File.Delete(media);

        Assert.Equal(SidecarWriteResult.MediaMissing, await WriteAsync());
        AssertOnlyTheseFiles();
    }

    [Theory]
    [InlineData("")]
    [InlineData("not xml")]
    [InlineData("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF")]
    [InlineData("<svg/>")]
    [InlineData("<!DOCTYPE a [<!ENTITY e \"x\">]><a>&e;</a>")]
    public async Task WriteAsync_DamagedSidecar_IsLeftAsItIs(string content)
    {
        File.WriteAllText(sidecar, content);

        Assert.Equal(SidecarWriteResult.Damaged, await WriteAsync());

        Assert.Equal(content, File.ReadAllText(sidecar));
        AssertOnlyTheseFiles("photo.jpg", "photo.jpg.xmp");
    }

    [Fact]
    public async Task WriteAsync_ReadOnlySidecar_IsReported()
    {
        File.WriteAllText(sidecar, ToolSidecars.Darktable);
        File.SetAttributes(sidecar, FileAttributes.ReadOnly);

        var result = await WriteAsync();
        File.SetAttributes(sidecar, FileAttributes.Normal);

        Assert.Equal(SidecarWriteResult.AccessDenied, result);
        Assert.Equal(ToolSidecars.Darktable, File.ReadAllText(sidecar));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteAsync_ReadOnlyFolder_IsReported(bool hasSidecar)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Uses Windows access rules.");
            return;
        }

        if (hasSidecar)
        {
            File.WriteAllText(sidecar, ToolSidecars.Darktable);
        }

        DenyNewFiles(deny: true);
        try
        {
            Assert.Equal(SidecarWriteResult.AccessDenied, await WriteAsync());
        }
        finally
        {
            DenyNewFiles(deny: false);
        }

        AssertOnlyTheseFiles(hasSidecar ? ["photo.jpg", "photo.jpg.xmp"] : ["photo.jpg"]);
    }

    [Theory]
    [InlineData(FileAccess.ReadWrite, FileShare.ReadWrite)]
    [InlineData(FileAccess.Read, FileShare.None)]
    [InlineData(FileAccess.Read, FileShare.Read)]
    public async Task WriteAsync_SidecarOpenElsewhere_IsReported_AndCanBeRetried(FileAccess access, FileShare share)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows locks open files.");
        File.WriteAllText(sidecar, ToolSidecars.Darktable);

        using (new FileStream(sidecar, FileMode.Open, access, share))
        {
            Assert.Equal(SidecarWriteResult.InUse, await WriteAsync());
        }

        Assert.Equal(ToolSidecars.Darktable, File.ReadAllText(sidecar));
        AssertOnlyTheseFiles("photo.jpg", "photo.jpg.xmp");
        Assert.Equal(SidecarWriteResult.Written, await WriteAsync());
    }

    [Fact]
    public async Task WriteAsync_InterruptedBeforeTheRename_KeepsTheOldSidecar()
    {
        File.WriteAllText(sidecar, ToolSidecars.Darktable);

        await Assert.ThrowsAsync<IOException>(() => WriteAsync(_ => throw new IOException("Disk gone.")));

        Assert.Equal(ToolSidecars.Darktable, File.ReadAllText(sidecar));
        AssertOnlyTheseFiles("photo.jpg", "photo.jpg.xmp");
    }

    [Theory]
    [InlineData(112)]
    [InlineData(39)]
    public async Task WriteAsync_DiskFull_IsReported_AndKeepsTheOldSidecar(int error)
    {
        File.WriteAllText(sidecar, ToolSidecars.Darktable);

        var result = await WriteAsync(_ => throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070000) | error));

        Assert.Equal(SidecarWriteResult.DiskFull, result);
        Assert.Equal(ToolSidecars.Darktable, File.ReadAllText(sidecar));
        AssertOnlyTheseFiles("photo.jpg", "photo.jpg.xmp");
    }

    [Fact]
    public async Task WriteAsync_CancelledBeforeTheRename_KeepsTheOldSidecar()
    {
        File.WriteAllText(sidecar, ToolSidecars.Darktable);
        using var cancellation = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WriteAsync(_ => cancellation.Cancel(), cancellationToken: cancellation.Token));

        Assert.Equal(ToolSidecars.Darktable, File.ReadAllText(sidecar));
        AssertOnlyTheseFiles("photo.jpg", "photo.jpg.xmp");
    }

    [Fact]
    public async Task WriteAsync_AfterACrash_ReplacesTheLeftoverFile()
    {
        File.WriteAllText(sidecar, ToolSidecars.Darktable);
        File.WriteAllText(sidecar + ISidecarWriter.TemporarySuffix, new string('x', 100_000));

        Assert.Equal(SidecarWriteResult.Written, await WriteAsync());

        AssertOnlyTheseFiles("photo.jpg", "photo.jpg.xmp");
        Assert.NotNull(XDocument.Load(sidecar).Root);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteAsync_AnotherToolSavesMeanwhile_KeepsItsVersion(bool hasSidecar)
    {
        if (hasSidecar)
        {
            File.WriteAllText(sidecar, ToolSidecars.Darktable);
        }

        var result = await WriteAsync(_ => File.WriteAllText(sidecar, ToolSidecars.Lightroom));

        Assert.Equal(SidecarWriteResult.InUse, result);
        Assert.Equal(ToolSidecars.Lightroom, File.ReadAllText(sidecar));
        AssertOnlyTheseFiles("photo.jpg", "photo.jpg.xmp");
    }

    [Fact]
    public async Task WriteAsync_OverlappingWrites_KeepEveryChange()
    {
        var writer = new XmpSidecarWriter(new SidecarLocator(), NullLogger<XmpSidecarWriter>.Instance);
        var tags = Enumerable.Range(0, 8).Select(number => $"tag{number}").ToList();

        var results = await Task.WhenAll(tags.Select(tag =>
            writer.WriteAsync(media, new SidecarUpdate { Tags = [TagName.From(tag)] }, TestContext.Current.CancellationToken)));

        Assert.All(results, result => Assert.Equal(SidecarWriteResult.Written, result));
        var written = XDocument.Load(sidecar).Descendants().Select(element => element.Value).ToHashSet();
        Assert.All(tags, tag => Assert.Contains(tag, written));
        AssertOnlyTheseFiles("photo.jpg", "photo.jpg.xmp");
    }

    // Far below the depth that overflows the stack (between 5,000 and 10,000), so a broken limit fails and doesn't crash.
    [Theory]
    [InlineData(XmpSidecarWriter.MaxDepth / 2, SidecarWriteResult.Written)]
    [InlineData(XmpSidecarWriter.MaxDepth * 2, SidecarWriteResult.Damaged)]
    public async Task WriteAsync_DeeplyNestedSidecar_IsLeftAsItIs(int depth, SidecarWriteResult expected)
    {
        var nested = string.Concat(Enumerable.Repeat("<a>", depth)) + string.Concat(Enumerable.Repeat("</a>", depth));
        var content = ToolSidecars.Lightroom.Replace("<core:creator>", "<core:creator>" + nested, StringComparison.Ordinal);
        File.WriteAllText(sidecar, content);

        Assert.Equal(expected, await WriteAsync());

        Assert.Equal(expected == SidecarWriteResult.Damaged, File.ReadAllText(sidecar) == content);
    }

    [Fact]
    public async Task WriteAsync_CarriageReturnInAForeignValue_Survives()
    {
        File.WriteAllText(sidecar, ToolSidecars.Lightroom.Replace("Someone", "One&#xD;Two", StringComparison.Ordinal));

        Assert.Equal(SidecarWriteResult.Written, await WriteAsync());

        Assert.Contains(XDocument.Load(sidecar).Descendants(), element => element.Value == "One\rTwo");
    }

    [Fact]
    public void AddMedia_RegistersTheWriter()
    {
        using var services = new ServiceCollection().AddLogging().AddMedia().BuildServiceProvider();

        Assert.IsType<XmpSidecarWriter>(services.GetRequiredService<ISidecarWriter>());
    }

    [SupportedOSPlatform("windows")]
    private void DenyNewFiles(bool deny)
    {
        var directory = new DirectoryInfo(folder.Path);
        var security = directory.GetAccessControl();
        var denial = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.CreateFiles, AccessControlType.Deny);
        if (deny)
        {
            security.AddAccessRule(denial);
        }
        else
        {
            security.RemoveAccessRule(denial);
        }

        directory.SetAccessControl(security);
    }

    private void AssertOnlyTheseFiles(params string[] names) =>
        Assert.Equal(names, Directory.GetFiles(folder.Path).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal));

    private Task<SidecarWriteResult> WriteAsync(Action<string>? beforeReplace = null, SidecarUpdate? update = null, CancellationToken? cancellationToken = null) =>
        new XmpSidecarWriter(new SidecarLocator(), NullLogger<XmpSidecarWriter>.Instance, beforeReplace)
            .WriteAsync(media, update ?? Update, cancellationToken ?? TestContext.Current.CancellationToken);
}
