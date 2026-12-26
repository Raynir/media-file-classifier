using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.UseCases.Libraries.BackUpLibrary;
using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;

namespace MediaFileClassifier.Ui.Backups;

/// <summary>
/// What a library's backups use: the folder, whether the thumbnails go in, the schedule of the automatic ones, and when
/// the last ones were made (E02-S09). Kept in the app settings under the library's ID, so a restore or a move doesn't
/// change them. Each method that saves leaves the other values as they are.
/// </summary>
/// <param name="settings">The app settings.</param>
public sealed class LibraryBackupSettings(ISettingsService settings)
{
    private const string KeyPrefix = "backups.";
    private const string SuggestedParent = "Media File Classifier backups";
    private const string FolderProperty = "folder";
    private const string ThumbnailsProperty = "includeThumbnails";
    private const string IntervalProperty = "schedule";
    private const string KeepLastProperty = "keepLast";
    private const string AutomaticThumbnailsProperty = "automaticThumbnails";
    private const string WeeklyOfferedProperty = "weeklyOffered";
    private const string LastBackupProperty = "lastBackupAt";
    private const string LastAutomaticProperty = "lastAutomatic";
    private const string AtProperty = "at";
    private const string FailureProperty = "failure";
    private const string MissingBytesProperty = "missingBytes";

    /// <summary>
    /// Gets or sets the folder that suggested backup folders go in, which tests replace.
    /// </summary>
    public string Documents { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    /// <summary>
    /// Gets the folder chosen for a library's backups, or the suggested one in Documents (D1014).
    /// </summary>
    /// <param name="id">The library.</param>
    /// <param name="libraryName">Its name, which the suggested folder is called.</param>
    /// <returns>The folder, which may not exist yet.</returns>
    public string Folder(Id<Library> id, string libraryName) => ChosenFolder(id) ?? SuggestedFolder(libraryName);

    /// <summary>
    /// Gets the folder kept for a library: the one chosen, or the one a backup was last made in.
    /// </summary>
    /// <param name="id">The library.</param>
    /// <returns>The folder, or <see langword="null"/> when there is none yet.</returns>
    public string? ChosenFolder(Id<Library> id) =>
        Value(id) is { } value && value.TryGetProperty(FolderProperty, out var folder) && folder.ValueKind == JsonValueKind.String && folder.GetString() is { Length: > 0 } path
            ? path
            : null;

    /// <summary>
    /// Gets whether manual backups of a library include the thumbnails.
    /// </summary>
    /// <param name="id">The library.</param>
    /// <returns><see langword="false"/> unless the user ticked it.</returns>
    public bool IncludeThumbnails(Id<Library> id) =>
        Value(id) is { } value && value.TryGetProperty(ThumbnailsProperty, out var include) && include.ValueKind == JsonValueKind.True;

    /// <summary>
    /// Remembers a library's choices.
    /// </summary>
    /// <param name="id">The library.</param>
    /// <param name="folder">The backup folder.</param>
    /// <param name="includeThumbnails">Whether the thumbnails go in.</param>
    public void Save(Id<Library> id, string folder, bool includeThumbnails) => Change(id, values =>
    {
        values[FolderProperty] = folder;
        values[ThumbnailsProperty] = includeThumbnails;
    });

    /// <summary>
    /// Gets what a library's automatic backups do.
    /// </summary>
    /// <param name="id">The library.</param>
    /// <returns>The choices; the schedule is off unless the user turned it on.</returns>
    public AutomaticBackupOptions Automatic(Id<Library> id)
    {
        if (Value(id) is not { } value)
        {
            return new AutomaticBackupOptions();
        }

        var interval = Text(value, IntervalProperty) is { } text
            && Enum.TryParse<BackupInterval>(text, ignoreCase: true, out var parsed)
            && Enum.IsDefined(parsed)
                ? parsed
                : BackupInterval.Off;
        var keepLast = Number(value, KeepLastProperty) is { } number
            ? (int)Math.Clamp(number, AutomaticBackupOptions.MinKeepLast, AutomaticBackupOptions.MaxKeepLast)
            : AutomaticBackupOptions.DefaultKeepLast;
        var thumbnails = value.TryGetProperty(AutomaticThumbnailsProperty, out var include) && include.ValueKind == JsonValueKind.True;
        return new AutomaticBackupOptions(interval, keepLast, thumbnails);
    }

    /// <summary>
    /// Remembers what a library's automatic backups do.
    /// </summary>
    /// <param name="id">The library.</param>
    /// <param name="options">The choices; a number to keep outside the limits becomes the nearest one.</param>
    public void SaveAutomatic(Id<Library> id, AutomaticBackupOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        Change(id, values =>
        {
            values[IntervalProperty] = options.Interval.ToString();
            values[KeepLastProperty] = Math.Clamp(options.KeepLast, AutomaticBackupOptions.MinKeepLast, AutomaticBackupOptions.MaxKeepLast);
            values[AutomaticThumbnailsProperty] = options.IncludeThumbnails;
        });
    }

    /// <summary>
    /// Gets whether turning on weekly backups was already offered for a library.
    /// </summary>
    /// <param name="id">The library.</param>
    /// <returns><see langword="true"/> once the offer was shown.</returns>
    public bool WeeklyOffered(Id<Library> id) =>
        Value(id) is { } value && value.TryGetProperty(WeeklyOfferedProperty, out var offered) && offered.ValueKind == JsonValueKind.True;

    /// <summary>
    /// Remembers that weekly backups were offered for a library, so it isn't offered again.
    /// </summary>
    /// <param name="id">The library.</param>
    public void RecordWeeklyOffer(Id<Library> id) => Change(id, values => values[WeeklyOfferedProperty] = true);

    /// <summary>
    /// Gets when the last successful backup of a library was made, manual or automatic.
    /// </summary>
    /// <param name="id">The library.</param>
    /// <returns>The time, or <see langword="null"/> when none is known.</returns>
    public DateTimeOffset? LastBackupAt(Id<Library> id) => Value(id) is { } value ? Time(value, LastBackupProperty) : null;

    /// <summary>
    /// Gets how the last automatic backup of a library ended. A failure is forgotten once any backup succeeds.
    /// </summary>
    /// <param name="id">The library.</param>
    /// <returns>The result, or <see langword="null"/> when there's none.</returns>
    public AutomaticBackupResult? LastAutomatic(Id<Library> id)
    {
        if (Value(id) is not { } value
            || !value.TryGetProperty(LastAutomaticProperty, out var result)
            || result.ValueKind != JsonValueKind.Object
            || Time(result, AtProperty) is not { } at)
        {
            return null;
        }

        BackUpLibraryFailure? failure = Text(result, FailureProperty) is not { } text
            ? null
            : Enum.TryParse<BackUpLibraryFailure>(text, out var parsed) && Enum.IsDefined(parsed) ? parsed : BackUpLibraryFailure.Other;
        return new AutomaticBackupResult(at, Text(result, FolderProperty) ?? string.Empty, failure, Number(result, MissingBytesProperty));
    }

    /// <summary>
    /// Remembers a successful backup.
    /// </summary>
    /// <param name="id">The library.</param>
    /// <param name="madeAt">When it was made.</param>
    /// <param name="folder">Where it is. It's kept as the library's backup folder when none was chosen yet.</param>
    /// <param name="isAutomatic">Whether the schedule made it.</param>
    public void RecordBackup(Id<Library> id, DateTimeOffset madeAt, string folder, bool isAutomatic) => Change(id, values =>
    {
        values[LastBackupProperty] = Text(madeAt);
        if (ChosenFolder(id) is null)
        {
            values[FolderProperty] = folder;
        }

        if (isAutomatic)
        {
            values[LastAutomaticProperty] = Json(new AutomaticBackupResult(madeAt, folder));
        }
        else if (LastAutomatic(id) is { Failure: not null })
        {
            values.Remove(LastAutomaticProperty);
        }
    });

    /// <summary>
    /// Remembers that an automatic backup failed.
    /// </summary>
    /// <param name="id">The library.</param>
    /// <param name="result">When and why.</param>
    public void RecordAutomaticFailure(Id<Library> id, AutomaticBackupResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        Change(id, values => values[LastAutomaticProperty] = Json(result));
    }

    /// <summary>
    /// Gets the folder suggested for a library's backups.
    /// </summary>
    /// <param name="libraryName">The library's name; characters a folder name can't have become <c>_</c>.</param>
    /// <returns>The folder.</returns>
    public string SuggestedFolder(string libraryName)
    {
        ArgumentNullException.ThrowIfNull(libraryName);

        var invalid = Path.GetInvalidFileNameChars();
        var name = new string([.. libraryName.Select(character => Array.IndexOf(invalid, character) < 0 ? character : '_')]).Trim().TrimEnd('.', ' ');
        return Path.Combine(Documents, SuggestedParent, name.Length == 0 ? "Library" : name);
    }

    private static string Key(Id<Library> id) => string.Concat(KeyPrefix, id.ToString());

    private static JsonObject Json(AutomaticBackupResult result)
    {
        var json = new JsonObject
        {
            [AtProperty] = Text(result.At),
            [FolderProperty] = result.Folder,
        };
        if (result.Failure is { } failure)
        {
            json[FailureProperty] = failure.ToString();
        }

        if (result.MissingBytes is { } missing)
        {
            json[MissingBytesProperty] = missing;
        }

        return json;
    }

    private static string Text(DateTimeOffset time) => time.ToString("O", CultureInfo.InvariantCulture);

    private static string? Text(JsonElement value, string property) =>
        value.TryGetProperty(property, out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;

    private static long? Number(JsonElement value, string property) =>
        value.TryGetProperty(property, out var number) && number.ValueKind == JsonValueKind.Number && number.TryGetInt64(out var parsed) ? parsed : null;

    private static DateTimeOffset? Time(JsonElement value, string property) =>
        DateTimeOffset.TryParse(Text(value, property), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time) ? time : null;

    private void Change(Id<Library> id, Action<JsonObject> change)
    {
        var key = Key(id);
        settings.Update(current =>
        {
            var values = current.Values.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.Object
                ? JsonObject.Create(value)!
                : [];
            change(values);
            return current with { Values = current.Values.With(key, JsonSerializer.SerializeToElement(values)) };
        });
    }

    private JsonElement? Value(Id<Library> id) =>
        settings.Current.Values.TryGetValue(Key(id), out var value) && value.ValueKind == JsonValueKind.Object ? value : null;
}
