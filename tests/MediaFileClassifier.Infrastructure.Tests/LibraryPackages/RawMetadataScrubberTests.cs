using MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

public sealed class RawMetadataScrubberTests
{
    [Theory]
    [InlineData(@"C:\Users\me\a.jpg")]
    [InlineData("c:/photos/a.jpg")]
    [InlineData(@"saved in D:\Private\notes")]
    [InlineData(@"\\nas\share\a.jpg")]
    [InlineData("/home/me/a.jpg")]
    [InlineData("from /storage/emulated/0/DCIM")]
    public void ContainsAbsolutePath_Path_IsFound(string text) => Assert.True(RawMetadataScrubber.ContainsAbsolutePath(text));

    [Theory]
    [InlineData("1/250")]
    [InlineData("f/2.8")]
    [InlineData("2024/07/01")]
    [InlineData("https://example.com/a/b")]
    [InlineData("album/IMG_0001.jpg")]
    [InlineData("Canon EOS R5")]
    [InlineData("12:30:00")]
    [InlineData(null)]
    public void ContainsAbsolutePath_OtherText_IsNotAPath(string? text) => Assert.False(RawMetadataScrubber.ContainsAbsolutePath(text));

    [Theory]
    [InlineData("""{"SourceFile":"x.jpg","Make":"Canon"}""", """{"Make":"Canon"}""")]
    [InlineData("""{"File":{"filename":"a.jpg","FileSize":10}}""", """{"File":{"FileSize":10}}""")]
    [InlineData("""{"Comment":"C:\\a\\b.jpg","Model":"R5"}""", """{"Model":"R5"}""")]
    [InlineData("""[{"Path":"/x/y"},"/home/a/b","ok",3]""", """[{},"ok",3]""")]
    [InlineData("""{"Make":"Canon"}""", """{"Make":"Canon"}""")]
    [InlineData("not json", "not json")]
    [InlineData(@"not json C:\a\b", null)]
    [InlineData("\"/home/me/a.jpg\"", null)]
    [InlineData(null, null)]
    public void Scrub_RemovesPathKeysAndPathValues(string? json, string? expected) => Assert.Equal(expected, RawMetadataScrubber.Scrub(json));
}
