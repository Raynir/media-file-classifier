using MediaFileClassifier.Ui.Processing;

namespace MediaFileClassifier.Ui.Tests.Processing;

/// <summary>
/// Tests for <see cref="JobName"/>: queue jobs name the folder, and keep the path for the tooltip (D1479).
/// </summary>
public sealed class JobNameTests
{
    [Theory]
    [InlineData(@"Hash D:\very\long\media", "Check files in media", @"D:\very\long\media")]
    [InlineData(@"Import D:\very\long\media", "Import media", @"D:\very\long\media")]
    [InlineData(@"Import 1 files into D:\media", "Import 1 file into media", @"D:\media")]
    [InlineData(@"Import 12 files into D:\media", "Import 12 files into media", @"D:\media")]
    [InlineData(@"Import changes in \\server\share\media\", "Import changes in media", @"\\server\share\media\")]
    [InlineData(@"Retry failed items in D:\media", "Retry failed items in media", @"D:\media")]
    [InlineData(@"Restore 1 item in D:\media", "Restore 1 item in media", @"D:\media")]
    [InlineData(@"Restore 3 items in D:\media", "Restore 3 items in media", @"D:\media")]
    [InlineData(@"Remove D:\media", "Remove media", @"D:\media")]
    [InlineData(@"Rescan D:\", @"Rescan D:\", @"D:\")]
    public void FolderJob_NamesTheFolder_AndKeepsThePath(string description, string name, string path)
        => Assert.Equal(new JobName(name, path), JobName.Of(description, TestLocalizer.EnUs()));

    [Theory]
    [InlineData("Rescan library")]
    [InlineData("Quick sync")]
    [InlineData("Remove 3 items from the library")]
    [InlineData("Analyze 2 items in a folder")]
    [InlineData("")]
    public void JobWithoutAPath_KeepsItsDescription(string description)
        => Assert.Equal(new JobName(description, null), JobName.Of(description, TestLocalizer.EnUs()));
}
