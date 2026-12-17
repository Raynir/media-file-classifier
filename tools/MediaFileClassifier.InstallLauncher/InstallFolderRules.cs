using System.Text;

namespace MediaFileClassifier.InstallLauncher;

/// <summary>
/// Decides whether a folder may take the app and builds the Setup.exe arguments (MFC-1159). Velopack deletes the whole
/// install folder on uninstall, so the target must be a folder of its own: missing, empty, or an earlier install of
/// this app. Pure path logic: nothing here touches the disk except <see cref="Validate"/> reading what is in the folder.
/// </summary>
public static class InstallFolderRules
{
    /// <summary>The folder name appended to a folder picked with Browse.</summary>
    public const string AppFolderName = "MediaFileClassifier";

    private const int MaxPathLength = 200;

    /// <summary>The outcome of <see cref="Validate"/>: the full path to install into, or why it was refused.</summary>
    public sealed class Result
    {
        public Result(string? folder, string? error)
        {
            Folder = folder;
            Error = error;
        }

        public string? Folder { get; }

        public string? Error { get; }

        public bool IsValid => Error is null;
    }

    /// <summary>Folders the app is never installed into or under: they need administrator rights.</summary>
    public static IReadOnlyList<string> ProtectedFolders(Func<string, string?> environment) =>
        new[] { "WINDIR", "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "ProgramData" }
            .Select(environment)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => TrimSeparators(value!))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>The folder a Browse choice installs into: the picked folder plus its own subfolder.</summary>
    public static string FromBrowse(string pickedFolder) =>
        Path.Combine(TrimSeparators(pickedFolder), AppFolderName);

    /// <summary>Checks the typed or picked folder. <paramref name="listEntries"/> returns the names in a folder, or null when it doesn't exist.</summary>
    public static Result Validate(string? input, IReadOnlyList<string> protectedFolders, Func<string, IReadOnlyList<string>?> listEntries)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return Refuse("Choose a folder.");
        }

        var text = input!.Trim().Trim('"');
        if (text.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || text.IndexOf('?') >= 0 || text.IndexOf('*') >= 0 || text.IndexOf('|') >= 0)
        {
            return Refuse("The folder name has characters Windows doesn't allow.");
        }

        if (text.StartsWith(@"\\", StringComparison.Ordinal) || text.StartsWith("//", StringComparison.Ordinal))
        {
            return Refuse("Network and device paths aren't supported. Choose a folder on a local drive.");
        }

        if (!Path.IsPathRooted(text) || text.Length < 3 || text[1] != ':' || (text[2] != '\\' && text[2] != '/'))
        {
            return Refuse(@"Enter a full path that starts with a drive, such as C:\Users\you\Apps\MediaFileClassifier.");
        }

        string full;
        try
        {
            full = TrimSeparators(Path.GetFullPath(text));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Refuse("That isn't a valid folder path.");
        }

        if (full.Length <= 3)
        {
            return Refuse("Don't install into the root of a drive. Choose a folder, for example D:\\Apps\\MediaFileClassifier.");
        }

        if (full.Length > MaxPathLength)
        {
            return Refuse("The path is too long. Choose a shorter folder.");
        }

        foreach (var protectedFolder in protectedFolders)
        {
            if (IsSameOrUnder(full, protectedFolder))
            {
                return Refuse($"{protectedFolder} is protected and needs administrator rights. Choose a folder in your own user folder or on another drive.");
            }
        }

        var entries = listEntries(full);
        if (entries is { Count: > 0 } && !LooksLikeEarlierInstall(entries))
        {
            return Refuse("That folder already has files in it, and uninstalling deletes the whole install folder. Choose an empty or new folder, or use Browse, which adds a MediaFileClassifier folder of its own.");
        }

        return new Result(full, null);
    }

    /// <summary>The arguments for Setup.exe: <c>--installto "folder"</c> then the extra arguments, each quoted when needed.</summary>
    public static string BuildSetupArguments(string folder, IEnumerable<string> extra)
    {
        var builder = new StringBuilder("--installto ").Append(Quote(folder));
        foreach (var argument in extra)
        {
            builder.Append(' ').Append(Quote(argument));
        }

        return builder.ToString();
    }

    private static bool LooksLikeEarlierInstall(IReadOnlyList<string> entries) =>
        entries.Any(entry => string.Equals(entry, "Update.exe", StringComparison.OrdinalIgnoreCase))
        && entries.Any(entry => string.Equals(entry, "current", StringComparison.OrdinalIgnoreCase))
        && entries.Any(entry => string.Equals(entry, "Media File Classifier.exe", StringComparison.OrdinalIgnoreCase));

    private static bool IsSameOrUnder(string path, string folder) =>
        string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string TrimSeparators(string path) =>
        path.Length > 3 ? path.TrimEnd('\\', '/') : path;

    private static string Quote(string argument) =>
        argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '\t', '"' }) < 0
            ? argument
            : "\"" + argument.Replace("\"", "\\\"") + "\"";

    private static Result Refuse(string error) => new(null, error);
}
