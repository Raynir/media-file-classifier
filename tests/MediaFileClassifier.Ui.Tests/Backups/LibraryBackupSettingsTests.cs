using System.Text.Json;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Ui.Backups;
using MediaFileClassifier.UseCases.Libraries.BackUpLibrary;
using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;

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

    [Fact]
    public void Automatic_IsOffWithFiveKept_UntilChosen()
    {
        Assert.Equal(new AutomaticBackupOptions(BackupInterval.Off, 5, IncludeThumbnails: false), bed.Settings.Automatic(id));
        Assert.Null(bed.Settings.LastBackupAt(id));
        Assert.Null(bed.Settings.LastAutomatic(id));
    }

    [Fact]
    public void EachSave_LeavesTheOtherValues()
    {
        var options = new AutomaticBackupOptions(BackupInterval.Weekly, 7, IncludeThumbnails: true);
        var failed = new AutomaticBackupResult(BackupBed.Now.AddDays(1), @"F:\Backups", BackUpLibraryFailure.NoSpace, 1234);
        bed.Settings.RecordBackup(id, BackupBed.Now, @"E:\First", isAutomatic: true);
        bed.Settings.RecordAutomaticFailure(id, failed);
        bed.Settings.SaveAutomatic(id, options);

        bed.Settings.Save(id, @"F:\Backups", includeThumbnails: false);

        Assert.Equal(options, bed.Settings.Automatic(id));
        Assert.Equal((@"F:\Backups", false), (bed.Settings.ChosenFolder(id), bed.Settings.IncludeThumbnails(id)));
        Assert.Equal(BackupBed.Now, bed.Settings.LastBackupAt(id));
        Assert.Equal(failed, bed.Settings.LastAutomatic(id));
        Assert.Equal(BackupInterval.Off, bed.Settings.Automatic(Id<Library>.New()).Interval);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(51, 50)]
    [InlineData(50, 50)]
    public void SaveAutomatic_KeepsTheNumberInItsLimits(int keepLast, int saved)
    {
        bed.Settings.SaveAutomatic(id, new AutomaticBackupOptions(BackupInterval.Daily, keepLast));

        Assert.Equal(saved, bed.Settings.Automatic(id).KeepLast);
    }

    [Theory]
    [InlineData("""{ "schedule": "Hourly", "keepLast": "many", "lastBackupAt": "yesterday", "lastAutomatic": 3 }""", 5)]
    [InlineData("""{ "schedule": "17", "keepLast": 900 }""", 50)]
    [InlineData("""[1]""", 5)]
    public void DamagedValues_AreTheDefaults(string json, int keepLast)
    {
        using var document = JsonDocument.Parse(json);
        var value = document.RootElement.Clone();
        bed.SettingsService.Update(current => current with { Values = current.Values.With($"backups.{id}", value) });

        Assert.Equal(new AutomaticBackupOptions(BackupInterval.Off, keepLast), bed.Settings.Automatic(id));
        Assert.Null(bed.Settings.LastBackupAt(id));
        Assert.Null(bed.Settings.LastAutomatic(id));
    }

    [Fact]
    public void RecordBackup_KeepsAChosenFolder_AndAManualOneEndsAFailure()
    {
        bed.Settings.RecordAutomaticFailure(id, new AutomaticBackupResult(BackupBed.Now, @"E:\First", BackUpLibraryFailure.Other));
        bed.Settings.RecordBackup(id, BackupBed.Now, @"E:\First", isAutomatic: false);
        Assert.Null(bed.Settings.LastAutomatic(id));

        bed.Settings.RecordBackup(id, BackupBed.Now, @"E:\Second", isAutomatic: true);
        bed.Settings.RecordBackup(id, BackupBed.Now.AddDays(1), @"E:\Second", isAutomatic: false);

        Assert.Equal(@"E:\First", bed.Settings.ChosenFolder(id));
        Assert.Equal(new AutomaticBackupResult(BackupBed.Now, @"E:\Second"), bed.Settings.LastAutomatic(id));
        Assert.Equal(BackupBed.Now.AddDays(1), bed.Settings.LastBackupAt(id));
    }
}
