namespace MediaFileClassifier.Testing.Files;

/// <summary>
/// A unique folder under <c>%TEMP%\mfc-tests</c>, deleted with everything in it on dispose. Deleting retries for about a second,
/// because SQLite connections and the operating system release files late.
/// </summary>
public sealed class TemporaryFolder : IDisposable
{
    private const int DeleteAttempts = 20;

    /// <summary>
    /// Creates the folder.
    /// </summary>
    public TemporaryFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mfc-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    /// <summary>
    /// Gets the full path of the folder.
    /// </summary>
    public string Path { get; }

    /// <summary>
    /// Combines <see cref="Path"/> with the given parts.
    /// </summary>
    /// <param name="parts">Path segments below the folder.</param>
    /// <returns>The combined path.</returns>
    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    /// <summary>
    /// Deletes a file or folder tree, retrying for about a second because SQLite connections and the operating system
    /// release files late. The only place in test code that deletes folders (D751): a test that needs a folder gone as part
    /// of its scenario, such as a removed folder or a symbolic link, calls this. A folder that is already gone is fine.
    /// </summary>
    /// <param name="path">Folder or symbolic link to delete.</param>
    /// <param name="recursive"><c>true</c> to delete the folder's contents too; a symbolic link is removed without its target.</param>
    /// <exception cref="IOException">The folder is still locked after the last attempt.</exception>
    public static void Delete(string path, bool recursive = true)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
#pragma warning disable RS0030 // The one place that deletes a folder: it retries on a file Windows releases late (D751).
                Directory.Delete(path, recursive);
#pragma warning restore RS0030
                return;
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == DeleteAttempts)
                {
                    throw;
                }

#pragma warning disable RS0030 // Backoff of the delete retry above; a synchronous helper has nothing to await (D751).
                Thread.Sleep(50);
#pragma warning restore RS0030
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        try
        {
            Delete(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The OS cleans the temp folder eventually.
        }
    }
}
