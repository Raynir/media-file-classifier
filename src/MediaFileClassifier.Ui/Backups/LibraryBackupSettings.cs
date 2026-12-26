using System.Text.Json;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;

namespace MediaFileClassifier.Ui.Backups;

/// <summary>
/// What a library's backups use: the folder and whether the thumbnails go in (E02-S09). Kept in the app settings under
/// the library's ID, so a restore or a move doesn't change them.
/// </summary>
/// <param name="settings">The app settings.</param>
public sealed class LibraryBackupSettings(ISettingsService settings)
{
    private const string KeyPrefix = "backups.";
    private const string SuggestedParent = "Media File Classifier backups";
    private const string FolderProperty = "folder";
    private const string ThumbnailsProperty = "includeThumbnails";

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
    /// Gets whether backups of a library include the thumbnails.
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
    public void Save(Id<Library> id, string folder, bool includeThumbnails)
    {
        var json = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            [FolderProperty] = folder,
            [ThumbnailsProperty] = includeThumbnails,
        });
        var key = Key(id);
        settings.Update(current => current with { Values = current.Values.With(key, json) });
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

    private JsonElement? Value(Id<Library> id) =>
        settings.Current.Values.TryGetValue(Key(id), out var value) && value.ValueKind == JsonValueKind.Object ? value : null;
}
