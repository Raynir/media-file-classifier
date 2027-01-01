using System.Buffers.Binary;
using System.Text;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Infrastructure.Abstractions.Frames;
using MediaFileClassifier.Infrastructure.Abstractions.Thumbnails;
using MediaFileClassifier.Infrastructure.Media.Formats;
using MediaFileClassifier.Infrastructure.Tests.Media.Thumbnails;
using MediaFileClassifier.Testing.Media;
using Microsoft.Extensions.DependencyInjection;
using static MediaFileClassifier.Infrastructure.Tests.Media.FormatTestSupport;
using static MediaFileClassifier.Infrastructure.Tests.Media.Mp4Samples;

namespace MediaFileClassifier.Infrastructure.Tests.Media;

/// <summary>
/// Tests for the QuickTime, Matroska, WebM and AVI handlers (E03-S08): detection by content, metadata and keyframes.
/// Tests that read frames skip where FFmpeg isn't installed, such as on CI.
/// </summary>
public sealed class VideoContainerTests
{
    private const string ContentIdentifier = "com.apple.quicktime.content.identifier";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("video-mov.mov", "mov")]
    [InlineData("video-mkv.mkv", "mkv")]
    [InlineData("video-webm.webm", "webm")]
    [InlineData("video-avi.avi", "avi")]
    public async Task DetectAsync_Sample_IsFoundByContent(string sample, string formatId)
    {
        var path = Path.Combine(SampleMedia.Directory, sample);
        foreach (var seekable in new[] { true, false })
        {
            var detection = await DetectFileAsync(path, seekable: seekable);

            Assert.Equal((formatId, MediaType.Video), (detection.Handler?.FormatId, detection.MediaType));
            Assert.Empty(detection.Warnings);
        }

        var renamed = await DetectFileAsync(path, "photo.jpg");
        Assert.Equal(formatId, renamed.Handler?.FormatId);
        Assert.Equal([new MediaFormatIssue(MediaFormatIssues.ExtensionMismatch, formatId)], renamed.Warnings);
    }

    [Theory]
    [InlineData("video-mov.mov", 192, 108, "h264", "aac")]
    [InlineData("video-mkv.mkv", 176, 144, "h264", "opus")]
    [InlineData("video-webm.webm", 160, 90, "vp9", "opus")]
    [InlineData("video-avi.avi", 128, 96, "mpeg4", "mp3")]
    public async Task Sample_HasMetadataThumbnailAndKeyframes(string sample, int width, int height, string videoCodec, string audioCodec)
    {
        ThumbnailTestSupport.RequireFfmpeg();
        using var services = ThumbnailTestSupport.CreateServices();
        var content = ThumbnailTestSupport.Content(Path.Combine(SampleMedia.Directory, sample));

        var (format, metadata) = await ThumbnailTestSupport.InspectAsync(services, content, sample);
        var thumbnails = await format.Handler!.ThumbnailGenerator.GenerateAsync(content, format, metadata, Token);
        var frames = await services.GetRequiredService<IFrameSampler>().SampleAsync(content, format, metadata, FrameSamplingOptions.Default, Token);

        Assert.Empty(metadata.Warnings);
        Assert.Equal((width, height), (metadata.Width, metadata.Height));
        Assert.InRange(metadata.Duration!.Value.TotalSeconds, 2.9, 3.15);
        Assert.Equal(10, metadata.FrameRate!.Value, 1);
        Assert.Equal((videoCodec, audioCodec), (metadata.VideoCodec, metadata.AudioCodec));
        Assert.Empty(thumbnails.Warnings);
        Assert.Equal((width, height), ThumbnailTestSupport.SizeOf(thumbnails.Images[ThumbnailSize.Large]));
        Assert.Empty(frames.Warnings);

        // The left half is red up to 1.5 s and blue after it.
        Assert.Contains(frames.Frames, frame => frame.Timestamp < TimeSpan.FromSeconds(1.4));
        Assert.Contains(frames.Frames, frame => frame.Timestamp > TimeSpan.FromSeconds(1.6));
        foreach (var frame in frames.Frames.Where(frame => Math.Abs(frame.Timestamp.TotalSeconds - 1.5) > 0.1))
        {
            var pixel = frame.Pixels.Read().Span[(((frame.Height / 2 * frame.Width) + (frame.Width / 4)) * 4)..];
            var isRed = pixel[0] > pixel[2] + 100;
            var isBlue = pixel[2] > pixel[0] + 100;
            Assert.Equal((frame.Timestamp.TotalSeconds < 1.5, frame.Timestamp.TotalSeconds > 1.5), (isRed, isBlue));
        }
    }

    [Fact]
    public async Task ExtractAsync_Mov_ReadsTheCreationTime()
    {
        ThumbnailTestSupport.RequireFfmpeg();
        using var services = ThumbnailTestSupport.CreateServices();

        var (_, metadata) = await ThumbnailTestSupport.InspectAsync(services, ThumbnailTestSupport.Content(SampleMedia.MovVideo), "a.mov");

        Assert.Equal(new DateTime(2026, 7, 2, 10, 20, 30), metadata.DateTaken);
    }

    [Theory]
    [InlineData("moov")]
    [InlineData("mdat")]
    [InlineData("wide")]
    [InlineData("free")]
    [InlineData("skip")]
    [InlineData("pnot")]
    public async Task DetectAsync_MovWithoutFileType_IsAMov(string firstBox)
    {
        // QuickTime files from before the ftyp box, such as those of old cameras.
        var movie = Movie(Track("vide", "jpeg"));
        var bytes = firstBox == "moov" ? movie : Concat(Box(firstBox, new byte[12]), movie);

        var detection = await DetectBytesAsync(bytes, "old.mov");

        Assert.Equal(("mov", MediaType.Video), (detection.Handler?.FormatId, detection.MediaType));
    }

    [Fact]
    public async Task DetectAsync_TextNamedMov_IsUnrecognized()
        => Assert.Equal(MediaFormatIssues.UnrecognizedContent, (await DetectBytesAsync("\0\0\0\u0004free text"u8.ToArray(), "a.mov")).Rejection?.Code);

    [Theory]
    [InlineData("isom", "clip.mov", "mp4")]
    [InlineData("qt  ", "clip.mp4", "mov")]
    public async Task DetectAsync_BrandAgainstTheExtension_TheBrandWins(string brand, string fileName, string formatId)
    {
        var detection = await DetectBytesAsync(Concat(FileType(brand), Movie(Track("vide", "avc1"))), fileName);

        Assert.Equal(formatId, detection.Handler?.FormatId);
        Assert.Equal([new MediaFormatIssue(MediaFormatIssues.ExtensionMismatch, formatId)], detection.Warnings);
    }

    [Theory]
    [InlineData("heic", "heic")]
    [InlineData("avif", "avif")]
    [InlineData("crx ", "raw")]
    public async Task DetectAsync_PictureBrandNamedMov_GoesToThePictureHandler(string brand, string formatId)
        => Assert.Equal(formatId, (await DetectBytesAsync(HeifSamples.FileType(brand, "miaf"), "a.mov")).Handler?.FormatId);

    [Fact]
    public async Task DetectAsync_LivePhotoSample_IsLeftOut()
    {
        var detection = await DetectFileAsync(SampleMedia.LivePhotoMov);

        Assert.Equal("mov", detection.Handler?.FormatId);
        Assert.Equal(new MediaFormatIssue(MediaFormatIssues.LivePhotoVideo), detection.Rejection);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task DetectAsync_AppleMetadata_OnlyTheContentIdentifierMakesALivePhoto(bool isLivePhoto, bool isoLayout)
    {
        // An ordinary iPhone video has the same metadata box with the other keys. Apple's box has no version and flags.
        string[] keys = ["com.apple.quicktime.make", "com.apple.quicktime.model", "com.apple.quicktime.creationdate", .. isLivePhoto ? [ContentIdentifier] : Array.Empty<string>()];
        var metadata = Concat(isoLayout ? new byte[4] : [], Box("hdlr", new byte[25]), Keys(keys), Box("ilst", new byte[16]));
        var bytes = Concat(FileType("qt  "), Movie(Track("vide", "hvc1"), Track("soun", "mp4a"), Box("meta", metadata)));

        var detection = await DetectBytesAsync(bytes, "IMG_0001.MOV");

        Assert.Equal(isLivePhoto ? MediaFormatIssues.LivePhotoVideo : null, detection.Rejection?.Code);
        Assert.Equal(!isLivePhoto, detection.IsSupported);
    }

    [Fact]
    public async Task DetectAsync_DamagedMetadataKeys_AreIgnored()
    {
        var keys = Box("keys", [0, 0, 0, 0, 255, 255, 255, 255, 127, 255, 255, 255, .. "mdta"u8, .. Encoding.ASCII.GetBytes(ContentIdentifier)]);
        foreach (var metadata in new[] { keys, Box("keys", new byte[3]), Box("keys", new byte[64]), new byte[2] })
        {
            var detection = await DetectBytesAsync(Concat(FileType("qt  "), Movie(Track("vide", "avc1"), Box("meta", metadata))), "a.mov");

            Assert.True(detection.IsSupported);
        }
    }

    [Theory]
    [InlineData("a.mov")]
    [InlineData("a.mkv")]
    [InlineData("a.webm")]
    [InlineData("a.avi")]
    public async Task DetectAsync_NoVideoTrack_IsRejected(string fileName)
    {
        var bytes = fileName switch
        {
            "a.mov" => Concat(FileType("qt  "), Movie(Track("soun", "mp4a"))),
            "a.avi" => Avi(List("hdrl", Chunk("avih", new byte[56]), List("strl", Chunk("strh", [.. "auds"u8, .. new byte[52]])))),
            _ => Matroska(Path.GetExtension(fileName) == ".mkv" ? "matroska" : "webm", Element(0x1654AE6B, Element(0xAE, Element(0x83, [2])))),
        };

        var detection = await DetectBytesAsync(bytes, fileName);

        Assert.Equal(Path.GetExtension(fileName)[1..], detection.Handler?.FormatId);
        Assert.Equal(MediaFormatIssues.NoVideoTrack, detection.Rejection?.Code);
    }

    [Theory]
    [InlineData("video-mov.mov")]
    [InlineData("video-mkv.mkv")]
    [InlineData("video-webm.webm")]
    [InlineData("video-avi.avi")]
    public async Task DetectAsync_DamagedSample_NeverThrows(string sample)
    {
        var original = await File.ReadAllBytesAsync(Path.Combine(SampleMedia.Directory, sample), Token);
        var registry = CreateRegistry();
        for (var length = 0; length < 1000; length += 7)
        {
            foreach (var seekable in new[] { true, false })
            {
                Stream cut = seekable ? new MemoryStream(original[..length]) : new NonSeekableStream(new MemoryStream(original[..length]));
                await registry.DetectAsync(cut, sample, Token);
            }
        }

        var random = new Random(669);
        for (var round = 0; round < 2000; round++)
        {
            var bytes = original.ToArray();
            for (var change = 0; change < 4; change++)
            {
                bytes[random.Next(change == 0 ? 100 : 1000)] = (byte)(random.Next(3) == 0 ? 0xFF : random.Next(256));
            }

            await registry.DetectAsync(new MemoryStream(bytes), sample, Token);
        }
    }

    [Fact]
    public async Task DetectAsync_MatroskaDocType_PicksTheHandler()
    {
        var tracks = Element(0x1654AE6B, Element(0xAE, Element(0xD7, [1]), Element(0x83, [0, 1])));

        Assert.Equal("webm", (await DetectBytesAsync(Matroska("webm\0", tracks), "a.mkv")).Handler?.FormatId);
        Assert.Equal("mkv", (await DetectBytesAsync(Matroska("matroska", tracks), "a.webm")).Handler?.FormatId);
        Assert.Equal("mkv", (await DetectBytesAsync(Matroska(null, tracks), "a.webm")).Handler?.FormatId);
        Assert.Equal(MediaFormatIssues.UnrecognizedContent, (await DetectBytesAsync(Matroska("other", tracks), "a.mkv")).Rejection?.Code);
    }

    [Fact]
    public async Task DetectAsync_MatroskaTracksAfterOtherElements_AreFound()
    {
        // A cluster with a known size can come first, and a track's codec settings hold bytes that look like a track type.
        var bytes = Matroska(
            "matroska",
            Element(0xEC, new byte[300]),
            Element(0x1F43B675, new byte[5000]),
            Element(0x1654AE6B, Element(0xAE, Element(0x83, [2]), Element(0x63A2, [0x83, 0x81, 1])), Element(0xAE, Element(0x83, [1]))));

        Assert.Equal(MediaType.Video, (await DetectBytesAsync(bytes, "a.mkv")).MediaType);
    }

    [Fact]
    public async Task DetectAsync_MatroskaWithoutTracks_IsDamaged()
    {
        byte[] unknownSizeCluster = [0x1F, 0x43, 0xB6, 0x75, 0xFF, 0xA3, 0x81, 1];

        Assert.Equal(MediaFormatIssues.DamagedFile, (await DetectBytesAsync(Matroska("webm", unknownSizeCluster), "a.webm")).Rejection?.Code);
        Assert.Equal(MediaFormatIssues.DamagedFile, (await DetectBytesAsync(Matroska("webm"), "a.webm")).Rejection?.Code);
    }

    [Fact]
    public async Task DetectAsync_AviWithoutStreamHeaders_IsDamaged()
        => Assert.Equal(MediaFormatIssues.DamagedFile, (await DetectBytesAsync(Avi(List("movi", new byte[64])), "a.avi")).Rejection?.Code);

    [Theory]
    [InlineData("vids")]
    [InlineData("iavs")]
    public async Task DetectAsync_AviVideoAfterOddSizedChunk_IsFound(string streamType)
    {
        var video = List("strl", Chunk("strh", [.. Encoding.ASCII.GetBytes(streamType), .. new byte[52]]));
        var audio = List("strl", Chunk("strh", [.. "auds"u8, .. new byte[52]]), Chunk("strn", new byte[5]));

        var detection = await DetectBytesAsync(Avi(List("INFO", new byte[20]), List("hdrl", Chunk("avih", new byte[56]), audio, video)), "a.avi");

        Assert.Equal(MediaType.Video, detection.MediaType);
    }

    [Fact]
    public async Task DetectAsync_WebPNamedAvi_IsStillAWebP()
        => Assert.Equal("webp", (await DetectFileAsync(SampleMedia.WebP, "a.avi")).Handler?.FormatId);

    [Fact]
    public async Task ReadAsync_MovieBoxLargerThanTheFile_IsNotAllocated()
    {
        // 60 MB declared, a few bytes there.
        var bytes = Concat(FileType("qt  "), [3, 0x93, 0x87, 0, .. "moov"u8, 0, 0]);
        var before = GC.GetAllocatedBytesForCurrentThread();

        var summary = await Mp4Structure.ReadAsync(new MemoryStream(bytes), Token);

        Assert.Null(summary.Tracks);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1_000_000);
    }

    [Theory]
    [InlineData("a.mov")]
    [InlineData("a.avi")]
    public async Task DetectAsync_EndlessEmptyParts_StopsEarly(string fileName)
    {
        // Two million empty parts: only the start is read.
        byte[] start = fileName == "a.avi" ? [.. "RIFF"u8, 0, 0, 0, 0, .. "AVI "u8] : FileType("qt  ");
        byte[] part = fileName == "a.avi" ? new byte[8] : Box("free", []);
        var bytes = new byte[start.Length + (2_000_000 * 8)];
        start.CopyTo(bytes, 0);
        for (var offset = start.Length; offset < bytes.Length; offset += 8)
        {
            part.CopyTo(bytes, offset);
        }

        using var content = new MemoryStream(bytes);
        var detection = await CreateRegistry().DetectAsync(content, fileName, Token);

        Assert.Equal(MediaFormatIssues.DamagedFile, detection.Rejection?.Code);
        Assert.InRange(content.Position, 0, 1_000_000);
    }

    private static byte[] Keys(params string[] names)
        => Box("keys", Concat([[0, 0, 0, 0, 0, 0, 0, (byte)names.Length], .. names.Select(name => Box("mdta", Encoding.ASCII.GetBytes(name)))]));

    private static byte[] Avi(params byte[][] chunks)
    {
        var data = Concat(chunks);
        return Chunk("RIFF", Concat([.. "AVI "u8], data));
    }

    private static byte[] List(string type, params byte[][] chunks) => Chunk("LIST", Concat([Encoding.ASCII.GetBytes(type), .. chunks]));

    private static byte[] Chunk(string type, byte[] data)
    {
        var size = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, data.Length);
        return Concat(Encoding.ASCII.GetBytes(type), size, data, new byte[data.Length % 2]);
    }

    /// <summary>
    /// Makes a Matroska file whose segment has no size, as a live recording writes it.
    /// </summary>
    private static byte[] Matroska(string? docType, params byte[][] elements)
        => Concat([
            Element(0x1A45DFA3, Element(0x4286, [1]), docType is null ? [] : Element(0x4282, Encoding.ASCII.GetBytes(docType))),
            [0x18, 0x53, 0x80, 0x67, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF],
            .. elements]);

    private static byte[] Element(uint id, params byte[][] children)
    {
        var data = Concat(children);
        var idBytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(idBytes, id);
        return Concat([.. idBytes.SkipWhile(value => value == 0)], [(byte)(0x40 | (data.Length >> 8)), (byte)data.Length], data);
    }
}
