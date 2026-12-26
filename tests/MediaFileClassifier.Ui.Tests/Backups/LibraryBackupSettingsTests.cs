using System.Text.Json;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;

namespace MediaFileClassifier.Ui.Tests.Backups;

/// <summary>
/// A library's backup choices (E02-S09, D1014).
/// </summary>
public sealed class LibraryBackupSettingsTests
{
    private readonly BackupBed bed = new();
    private readonly Id<Library> id = Id<Library>.New();

    [Fact]
    public void WithoutChoices_SuggestsAFolderInDocuments_AndNoThumbnails()
    {
        Assert.Equal(Path.Combine(@"C:\Docs", "Media File Classifier backups", "Photos"), bed.Settings.Folder(id, "Photos"));
        Assert.Null(bed.Settings.ChosenFolder(id));
        Assert.False(bed.Settings.IncludeThumbnails(id));
    }

    [Theory]
    [InlineData("A:B/C?", "A_B_C_")]
    [InlineData("  Trips. . ", "Trips")]
    [InlineData(" ... ", "Library")]
    public void SuggestedFolder_MakesAValidName(string name, string expected) =>
        Assert.Equal(expected, Path.GetFileName(bed.Settings.SuggestedFolder(name)));

    [Fact]
    public void Save_IsKeptPerLibrary()
    {
        var other = Id<Library>.New();

        bed.Settings.Save(id, BackupBed.Folder, includeThumbnails: true);

        Assert.Equal((BackupBed.Folder, true), (bed.Settings.Folder(id, "Renamed"), bed.Settings.IncludeThumbnails(id)));
        Assert.Null(bed.Settings.ChosenFolder(other));
        Assert.False(bed.Settings.IncludeThumbnails(other));
    }

    [Theory]
    [InlineData("\"text\"")]
    [InlineData("{}")]
    [InlineData("{\"folder\":\"\",\"includeThumbnails\":\"yes\"}")]
    [InlineData("{\"folder\":3}")]
    public void ADamagedValue_CountsAsNoChoice(string json)
    {
        var value = JsonSerializer.Deserialize<JsonElement>(json);
        bed.SettingsService.Update(current => current with { Values = current.Values.With("backups." + id, value) });

        Assert.Null(bed.Settings.ChosenFolder(id));
        Assert.False(bed.Settings.IncludeThumbnails(id));
    }
}
