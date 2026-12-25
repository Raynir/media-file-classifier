using System.Text.Json;
using System.Text.Json.Serialization;
using MediaFileClassifier.Infrastructure.DataAccess.Libraries;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryBackups;

/// <summary>
/// What replaced the data in a <c>before-restore-…</c> folder.
/// </summary>
/// <param name="RestoredBackupAt">When the restored backup was made, or <c>null</c> when a restore was undone.</param>
internal sealed record RestoreInfo(DateTimeOffset? RestoredBackupAt)
{
    /// <summary>
    /// Writes it into a folder.
    /// </summary>
    /// <param name="folder">The folder.</param>
    public void Write(string folder) =>
        File.WriteAllBytes(Path.Combine(folder, RestoreFolders.InfoFileName), JsonSerializer.SerializeToUtf8Bytes(this, RestoreInfoContext.Default.RestoreInfo));

    /// <summary>
    /// Reads it from a folder.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <returns>It, or an empty one when it can't be read: the data is listed, but not offered as an undo.</returns>
    public static RestoreInfo Read(string folder)
    {
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllBytes(Path.Combine(folder, RestoreFolders.InfoFileName)), RestoreInfoContext.Default.RestoreInfo)
                ?? new RestoreInfo(RestoredBackupAt: null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new RestoreInfo(RestoredBackupAt: null);
        }
    }
}

/// <summary>
/// JSON of <see cref="RestoreInfo"/>.
/// </summary>
[JsonSerializable(typeof(RestoreInfo))]
internal sealed partial class RestoreInfoContext : JsonSerializerContext;
