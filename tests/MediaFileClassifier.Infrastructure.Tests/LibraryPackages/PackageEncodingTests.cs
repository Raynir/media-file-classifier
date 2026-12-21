using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

public sealed class PackageEncodingTests
{
    [Fact]
    public void Decoders_ReadWhatTheEncodersWrite()
    {
        var id = Guid.CreateVersion7();
        var time = new DateTimeOffset(2026, 12, 21, 10, 15, 0, TimeSpan.FromHours(3));

        Assert.Equal(id, PackageEncoding.ReadGuid(PackageEncoding.Guid(id)));
        Assert.Equal(time, PackageEncoding.ReadTime(PackageEncoding.Time(time)));
        Assert.Equal(time.Offset, PackageEncoding.ReadTime(PackageEncoding.Time(time)).Offset);
        Assert.Equal(UInt128.MaxValue - 5, PackageEncoding.ReadHash128(PackageEncoding.Hash((UInt128?)(UInt128.MaxValue - 5))));
        Assert.Equal(0xF0F0_0000_0000_0001UL, PackageEncoding.ReadHash64(PackageEncoding.Hash((ulong?)0xF0F0_0000_0000_0001UL)));
        Assert.Null(PackageEncoding.ReadHash128(null));
        Assert.Null(PackageEncoding.ReadHash64(null));
        Assert.Equal(MediaType.AnimatedImage, PackageEncoding.ReadName<MediaType>(PackageEncoding.Name<MediaType>(MediaType.AnimatedImage)));
    }

    [Theory]
    [InlineData("Hologram")]
    [InlineData("1")]
    [InlineData("image")]
    [InlineData(" Image")]
    [InlineData("Image ")]
    [InlineData("Image, Video")]
    [InlineData("")]
    [InlineData(null)]
    public void ReadName_NotAnExactMemberName_IsNull(string? text)
    {
        Assert.Null(PackageEncoding.ReadName<MediaType>(text));
    }

    [Fact]
    public void Decoders_WrongLengthOrText_ThrowInvalidData()
    {
        Assert.Throws<InvalidDataException>(() => PackageEncoding.ReadGuid(new byte[15]));
        Assert.Throws<InvalidDataException>(() => PackageEncoding.ReadHash128(new byte[8]));
        Assert.Throws<InvalidDataException>(() => PackageEncoding.ReadHash64(new byte[16]));
        Assert.Throws<InvalidDataException>(() => PackageEncoding.ReadTime("yesterday"));
        Assert.Throws<InvalidDataException>(() => PackageEncoding.ReadTime("2026-12-21T10:15:00"));
    }
}
