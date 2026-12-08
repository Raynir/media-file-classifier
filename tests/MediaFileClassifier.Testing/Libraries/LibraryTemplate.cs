using MediaFileClassifier.Testing.Files;

namespace MediaFileClassifier.Testing.Libraries;

/// <summary>
/// One migrated, empty library per test process, built lazily and thread-safely on first use. Tests copy its files into
/// their own folder instead of creating and migrating a library each time (D742). The template is never opened by a
/// test, so nothing is shared: every copy is an independent library. It is deleted when the process exits.
/// </summary>
public sealed class LibraryTemplate
{
    private readonly Lazy<Task<string>> template;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryTemplate"/> class.
    /// </summary>
    /// <param name="libraryName">Name of the library folder without <c>.mfc</c>, which the build creates.</param>
    /// <param name="build">Creates the library in the given parent folder, then closes it completely, so its files are
    /// a single database file and the folders the library needs.</param>
    public LibraryTemplate(string libraryName, Func<string, Task> build)
    {
        template = new Lazy<Task<string>>(() => Task.Run(() => BuildAsync(libraryName, build)));
    }

    /// <summary>
    /// Copies the template's files into a library folder that does not exist yet.
    /// </summary>
    /// <param name="libraryDirectory">The library folder to create, e.g. <see cref="TemporaryLibrary.LibraryDirectory"/>.</param>
    /// <returns>A task that completes when the files are copied.</returns>
    public async Task CopyToAsync(string libraryDirectory)
    {
        var source = await template.Value.ConfigureAwait(false);
        Copy(source, libraryDirectory);
    }

    private static async Task<string> BuildAsync(string libraryName, Func<string, Task> build)
    {
        var folder = new TemporaryFolder();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => folder.Dispose();
        await build(folder.Path).ConfigureAwait(false);
        return folder.Combine(libraryName + ".mfc");
    }

    private static void Copy(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            // The lock file belongs to whoever opens the library; a WAL left by the build is part of its state, so it is copied.
            if (!file.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
            }
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            Copy(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }
}
