using System.Runtime.InteropServices;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Diagnostics;

/// <summary>
/// Gathers what a report must not show (E19-S08-T02, D853): the user's profile and name, the computer's name, the
/// recent libraries' folders and names, and from the open library its collection, tag, saved-search and folder names
/// and its recent and saved search text. A part that can't be read is left out; the paths are redacted anyway.
/// </summary>
/// <param name="settings">The app settings, with the recent libraries.</param>
/// <param name="session">The open library, if any.</param>
/// <param name="paths">The app folders.</param>
/// <param name="logger">Logs the parts that couldn't be read.</param>
public sealed partial class RedactionContextSource(ISettingsService settings, ILibrarySession session, IAppPaths paths, ILogger<RedactionContextSource> logger)
{
    /// <summary>
    /// Gathers the context.
    /// </summary>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <returns>What to redact.</returns>
    public async Task<RedactionContext> GetAsync(CancellationToken cancellationToken)
    {
        var libraries = new List<string>();
        var names = new List<string>();
        var searches = new List<string>();
        if (session.Current is { } library)
        {
            libraries.Add(library.Layout.RootDirectory);
            names.Add(library.Library.Name);
            await ReadLibraryAsync(library, names, searches, cancellationToken).ConfigureAwait(false);
        }

        foreach (var recent in settings.Current.RecentLibraries ?? [])
        {
            libraries.Add(recent.Path);
            names.Add(recent.Name);
        }

        return new RedactionContext
        {
            UserProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            AppDataDirectory = paths.DataDirectory,
            ProgramDirectories = ProgramDirectories(),
            LibraryDirectories = libraries,
            Names = names,
            SearchTexts = searches,
            UserName = Environment.UserName,
            MachineName = Environment.MachineName,
        };
    }

    private static List<string> ProgramDirectories()
    {
        var directories = new List<string> { AppContext.BaseDirectory, RuntimeEnvironment.GetRuntimeDirectory() };
        foreach (var folder in (ReadOnlySpan<Environment.SpecialFolder>)[Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86])
        {
            if (Environment.GetFolderPath(folder) is { Length: > 0 } path)
            {
                directories.Add(path);
            }
        }

        return directories;
    }

    private async Task ReadLibraryAsync(IOpenLibrary library, List<string> names, List<string> searches, CancellationToken cancellationToken)
    {
        try
        {
            names.AddRange((await library.Collections.GetAllAsync(cancellationToken).ConfigureAwait(false)).Select(collection => collection.Name));
            names.AddRange((await library.Metadata.GetUserTagsAsync(cancellationToken).ConfigureAwait(false)).Select(tag => tag.Tag.Value));
            names.AddRange((await library.Folders.GetAllAsync(cancellationToken).ConfigureAwait(false))
                .Select(folder => Path.GetFileName(Path.TrimEndingDirectorySeparator(folder.DisplayPath)))
                .Where(name => name.Length > 0));
            foreach (var saved in await library.SavedSearches.GetAllAsync(cancellationToken).ConfigureAwait(false))
            {
                names.Add(saved.Name);
                var query = saved.Query;
                searches.Add(query.Text);
                names.AddRange(new[] { query.SimilarName, query.ImageName }.OfType<string>());
            }

            foreach (var recent in await library.SearchHistory.GetRecentAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                searches.Add(recent.Text);
                if (recent.SourceName is { } source)
                {
                    names.Add(source);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Closed meanwhile, or a damaged library: the names read so far still count.
            LogNamesUnreadable(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't read the names of the open library for a diagnostics report")]
    private partial void LogNamesUnreadable(Exception exception);
}
