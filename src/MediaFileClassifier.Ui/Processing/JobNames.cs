using System.Text.RegularExpressions;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Processing;

/// <summary>
/// A job's name in the UI (D1479): a job about a folder names the folder, not its whole path. Jobs are stored with an
/// English description that carries the path, so the name is read back from it; other jobs keep their description.
/// </summary>
/// <param name="Name">The name to show.</param>
/// <param name="Path">The folder's full path, for the tooltip, or <see langword="null"/> for a job without one.</param>
internal sealed partial record JobName(string Name, string? Path)
{
    // A rooted path: a drive letter or a network share. "Remove 3 items from the library" has none.
    private const string Folder = @"(?<path>(?:[A-Za-z]:[\\/]|\\\\).*)";

    private static readonly (Regex Pattern, string Key)[] Forms =
    [
        (HashForm(), "Job_CheckFiles"),
        (ImportIntoForm(), "Job_ImportFiles"),
        (ImportChangesForm(), "Job_ImportChanges"),
        (ImportForm(), "Job_Import"),
        (RetryForm(), "Job_RetryFailed"),
        (RestoreForm(), "Job_Restore"),
        (RemoveForm(), "Job_RemoveFolder"),
        (RescanForm(), "Job_Rescan"),
    ];

    /// <summary>
    /// Reads a job's description.
    /// </summary>
    /// <param name="description">The stored description.</param>
    /// <param name="localizer">UI strings.</param>
    /// <returns>The name and the path.</returns>
    public static JobName Of(string description, Localizer localizer)
    {
        foreach (var (pattern, key) in Forms)
        {
            var match = pattern.Match(description);
            if (!match.Success)
            {
                continue;
            }

            var path = match.Groups["path"].Value;
            var folder = FolderName(path);
            var name = int.TryParse(match.Groups["count"].ValueSpan, out var count)
                ? localizer.Plural(key, count, Localization.Format.Number(count), folder)
                : localizer.Format(key, folder);
            return new JobName(name, path);
        }

        return new JobName(description, null);
    }

    // A drive has no name of its own, so it stays as it is.
    private static string FolderName(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        var name = trimmed[(trimmed.LastIndexOfAny(['\\', '/']) + 1)..];
        return name.Length == 0 || name.EndsWith(':') ? path : name;
    }

    [GeneratedRegex("^Hash " + Folder + "$")]
    private static partial Regex HashForm();

    [GeneratedRegex("^Import (?<count>[0-9]+) files into " + Folder + "$")]
    private static partial Regex ImportIntoForm();

    [GeneratedRegex("^Import changes in " + Folder + "$")]
    private static partial Regex ImportChangesForm();

    [GeneratedRegex("^Import " + Folder + "$")]
    private static partial Regex ImportForm();

    [GeneratedRegex("^Retry failed items in " + Folder + "$")]
    private static partial Regex RetryForm();

    [GeneratedRegex("^Restore (?<count>[0-9]+) items? in " + Folder + "$")]
    private static partial Regex RestoreForm();

    [GeneratedRegex("^Remove " + Folder + "$")]
    private static partial Regex RemoveForm();

    [GeneratedRegex("^Rescan " + Folder + "$")]
    private static partial Regex RescanForm();
}
