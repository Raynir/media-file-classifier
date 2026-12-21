namespace MediaFileClassifier.Ui.Export;

/// <summary>
/// Tells how much room a drive has, for the export's free-space check (E07-S08 section 2.4).
/// </summary>
public interface IDriveSpace
{
    /// <summary>
    /// Gets the free bytes of the drive that holds a path.
    /// </summary>
    /// <param name="path">A file or folder path.</param>
    /// <returns>The drive's name, e.g. <c>D:</c>, and its free bytes, or <see langword="null"/> when they can't be told (a network share, a path with no drive).</returns>
    (string Drive, long FreeBytes)? Get(string path);
}

/// <summary>
/// Reads the free space with <see cref="DriveInfo"/>.
/// </summary>
public sealed class DriveInfoSpace : IDriveSpace
{
    /// <inheritdoc />
    public (string Drive, long FreeBytes)? Get(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return null;
            }

            var drive = new DriveInfo(root);
            return (root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), drive.AvailableFreeSpace);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }
}
