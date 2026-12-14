using System.Globalization;
using MediaFileClassifier.Infrastructure.Abstractions.Diagnostics;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;

namespace MediaFileClassifier.Infrastructure.Diagnostics;

/// <summary>
/// Saves crash reports as <c>crash-yyyyMMdd-HHmmss.txt</c> in <c>logs\crash-reports</c> (E19-S08-T01, D855). Old
/// reports are deleted by name pattern and age only, so nothing else in the folder is ever touched.
/// </summary>
/// <param name="paths">The app folders.</param>
public sealed class CrashReportStore(IAppPaths paths) : ICrashReportStore
{
    /// <summary>The name of the reports folder in the logs folder.</summary>
    public const string FolderName = "crash-reports";

    private const string Prefix = "crash-";
    private const string Extension = ".txt";

    /// <inheritdoc />
    public string Directory => Path.Combine(paths.LogsDirectory, FolderName);

    /// <inheritdoc />
    public string Save(DateTimeOffset startedAt, string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        System.IO.Directory.CreateDirectory(Directory);
        var name = Prefix + startedAt.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + Extension;
        var file = Path.Combine(Directory, name);
        var temporary = file + ".tmp";
        try
        {
            File.WriteAllText(temporary, text);
            File.Move(temporary, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A half-written copy would never be pruned: the retention only deletes .txt files.
            TryDelete(temporary);
            throw;
        }

        return file;
    }

    /// <inheritdoc />
    public int DeleteOlderThan(DateTimeOffset cutoff)
    {
        if (!System.IO.Directory.Exists(Directory))
        {
            return 0;
        }

        var deleted = 0;
        try
        {
            foreach (var file in System.IO.Directory.EnumerateFiles(Directory, Prefix + "*" + Extension, SearchOption.TopDirectoryOnly))
            {
                // EnumerateFiles' pattern also matches longer extensions such as ".txtx" on Windows: check it exactly.
                if (!string.Equals(Path.GetExtension(file), Extension, StringComparison.OrdinalIgnoreCase)
                    || new DateTimeOffset(File.GetLastWriteTimeUtc(file)) >= cutoff)
                {
                    continue;
                }

                // Open in an editor: it goes at a later start.
                if (TryDelete(file))
                {
                    deleted++;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The folder went away meanwhile.
        }

        return deleted;
    }

    private static bool TryDelete(string file)
    {
        try
        {
            File.Delete(file);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
