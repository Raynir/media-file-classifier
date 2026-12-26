using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;

namespace MediaFileClassifier.UseCases.Diagnostics;

/// <summary>
/// Removes paths and names from the log lines of a report before it is shown, copied or saved (E19-S08-T02, D853).
/// One instance redacts one report, so the same file or folder keeps its number throughout it.
/// </summary>
/// <remarks>
/// <para>Paths: a rooted path (<c>D:\…</c>, <c>\\server\share\…</c>, <c>/home/…</c>) is found inside double quotes, where
/// the log writes every string value (D-new: log values quoted), inside the single quotes of .NET exception messages,
/// and unquoted. Its folders and files become <c>&lt;folder N&gt;</c> and <c>&lt;file N&gt;</c> (extension kept),
/// the user's profile <c>%USERPROFILE%</c>, a library folder <c>&lt;library&gt;</c>, the app's data folder
/// <c>&lt;app data&gt;</c>, and program folders stay. An unquoted path has no clear end, so its last part runs to its
/// file extension or, for a folder, to the next punctuation: it may take a few words too many, never too few.
/// A quoted value that is a bare file name becomes <c>&lt;file N&gt;</c>, and one that holds a backslash but has no
/// root <c>&lt;path N&gt;</c>.</para>
/// <para>Names: the known library, collection, tag, saved-search and folder names become <c>&lt;name N&gt;</c>, search
/// text <c>&lt;search text&gt;</c>, wherever they appear as whole words, case ignored; also a quoted value after the words
/// library, collection, tag or saved search. Names of one character and names of digits only are left, as they say
/// nothing about the user and would mask dates and counts.</para>
/// </remarks>
public sealed partial class ReportRedactor
{
    private const int MinimumNameLength = 2;

    // Folder names that say nothing about the user, kept so a path stays readable.
    private static readonly HashSet<string> WellKnownFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "AppData", "Local", "LocalLow", "Roaming", "Temp", "Desktop", "Documents", "Downloads", "Pictures", "Videos", "Music", "OneDrive",
    };

    // The parts of a library folder the app makes.
    private static readonly HashSet<string> LibraryEntries = new(StringComparer.OrdinalIgnoreCase)
    {
        LibraryLayout.DatabaseFileName, LibraryLayout.DatabaseFileName + "-wal", LibraryLayout.DatabaseFileName + "-shm", LibraryLayout.LockFileName,
        LibraryLayout.ThumbnailsFolderName, LibraryLayout.BackupsFolderName, LibraryLayout.CoversFolderName, LibraryLayout.SearchImagesFolderName,
    };

    // A quoted value without a folder is a file name only with one of these extensions: a dotted setting key, version or
    // host name ("appearance.theme", "10.0.26300", "www.example.dev") is no file. Paths are redacted whatever they end in.
    private static readonly HashSet<string> FileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".gif", ".bmp", ".dib", ".tif", ".tiff", ".webp", ".heic", ".heif", ".hif", ".heics", ".heifs", ".avif",
        ".avifs", ".jxl", ".ico", ".svg",
        ".psd", ".dng", ".raw", ".cr2", ".cr3", ".nef", ".nrw", ".arw", ".srf", ".sr2", ".orf", ".rw2", ".raf", ".pef", ".srw", ".x3f", ".3fr",
        ".mp4", ".m4v", ".mov", ".qt", ".avi", ".wmv", ".asf", ".mkv", ".webm", ".flv", ".mpg", ".mpeg", ".m2ts", ".mts", ".ts", ".3gp", ".3g2",
        ".vob", ".ogv", ".mp3", ".m4a", ".wav", ".flac", ".ogg", ".opus", ".aac", ".wma", ".xmp", ".aae", ".thm", ".lrv", ".txt", ".pdf",
        ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".zip", ".7z", ".rar", ".csv", ".htm", ".html", ".tmp", ".bak", ".db", ".lnk",
    };

    private readonly List<(string Prefix, PrefixKind Kind, int Index)> prefixes = [];
    private readonly Dictionary<string, string> nameReplacements = new(StringComparer.OrdinalIgnoreCase);
    private readonly Regex? names;
    private readonly Dictionary<string, int> files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> otherPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> maskedNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? userProfile;

    /// <summary>
    /// Initializes a new instance of the <see cref="ReportRedactor"/> class.
    /// </summary>
    /// <param name="context">What to remove.</param>
    public ReportRedactor(RedactionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        userProfile = Normalize(context.UserProfile);
        for (var i = 0; i < context.LibraryDirectories.Count; i++)
        {
            AddPrefix(context.LibraryDirectories[i], PrefixKind.Library, i);
        }

        AddPrefix(context.AppDataDirectory, PrefixKind.AppData, 0);
        foreach (var directory in context.ProgramDirectories)
        {
            AddPrefix(directory, PrefixKind.Program, 0);
        }

        AddPrefix(context.UserProfile, PrefixKind.UserProfile, 0);

        // The longest prefix wins: a library inside the user's folder is a library.
        prefixes.Sort((a, b) => b.Prefix.Length.CompareTo(a.Prefix.Length));

        foreach (var text in context.SearchTexts)
        {
            AddName(text, "<search text>");
        }

        AddName(context.UserName, "<user>");
        AddName(context.MachineName, "<computer>");
        foreach (var name in context.Names)
        {
            AddName(name, null);
        }

        if (nameReplacements.Count > 0)
        {
            var alternation = string.Join('|', nameReplacements.Keys.OrderByDescending(key => key.Length).Select(Regex.Escape));
            names = new Regex(
                $@"(?<![\p{{L}}\p{{N}}_])(?:{alternation})(?![\p{{L}}\p{{N}}_])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(2));
        }
    }

    private enum PrefixKind
    {
        Library,
        AppData,
        Program,
        UserProfile,
    }

    /// <summary>
    /// Redacts a log line, or any text.
    /// </summary>
    /// <param name="line">The line.</param>
    /// <returns>The line without paths and names.</returns>
    public string Redact(string line)
    {
        ArgumentNullException.ThrowIfNull(line);

        // A quoted value after "library", "collection", "tag" or "saved search" is a name, unless it is a path.
        var named = KeywordValue().Replace(line, match => RootLength(match.Groups["value"].Value, 0) > 0
            ? match.Value
            : $"{match.Groups["keyword"].Value}\"{NameToken(match.Groups["value"].Value)}\"");
        var paths = new List<(int Start, int End)>();
        var redacted = RedactPaths(named, paths);

        // What the path pass wrote (placeholders and kept program folders) is never masked again.
        return RedactNames(redacted, paths);
    }

    private static string? Normalize(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return null;
        }

        var trimmed = directory.Trim().Replace('/', '\\').TrimEnd('\\');
        return trimmed.Length < 2 ? null : trimmed;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static bool IsSeparator(char c) => c is '\\' or '/';

    // Characters that can't be in a Windows path, and the colon, which in a log line ends one ("… D:\x: access denied").
    private static bool EndsPath(char c) => c is '"' or '\'' or '<' or '>' or '|' or '*' or '?' or '\r' or '\n' or '\t' or ':';

    private static string? ExtensionOf(string segment)
    {
        var dot = segment.LastIndexOf('.');
        if (dot <= 0 || segment.Length - dot - 1 is < 1 or > 10)
        {
            return null;
        }

        for (var i = dot + 1; i < segment.Length; i++)
        {
            if (!IsWordChar(segment[i]))
            {
                return null;
            }
        }

        return segment[dot..];
    }

    // The length of the root of a path starting at the index, or 0 when none starts there.
    private static int RootLength(string text, int at)
    {
        var before = at == 0 ? ' ' : text[at - 1];
        if (IsWordChar(before) || before is '\\' or '%')
        {
            return 0;
        }

        var rest = text.Length - at;
        if (rest >= 3 && char.IsAsciiLetter(text[at]) && text[at + 1] == ':' && IsSeparator(text[at + 2]))
        {
            return 3;
        }

        // \\server\share, or //server/share outside a URL.
        if (rest >= 3 && IsSeparator(text[at]) && text[at + 1] == text[at] && IsWordChar(text[at + 2]) && before is not ':' and not '/')
        {
            return 2;
        }

        // Home folders on other platforms (the Android head comes later).
        foreach (var root in (ReadOnlySpan<string>)["/home/", "/Users/", "/storage/", "/sdcard/", "/mnt/", "/media/"])
        {
            if (before is not '/' && text.AsSpan(at).StartsWith(root, StringComparison.Ordinal))
            {
                return 1;
            }
        }

        return 0;
    }

    private static bool IsBareFileName(string value)
    {
        if (value.Length == 0 || value.Length > 260 || char.IsWhiteSpace(value[0]) || ExtensionOf(value) is not { } extension
            || !FileExtensions.Contains(extension))
        {
            return false;
        }

        foreach (var c in value)
        {
            if (IsSeparator(c) || EndsPath(c))
            {
                return false;
            }
        }

        // A version such as 1.6.0, or a decimal number, is no file.
        return value.Any(char.IsLetter);
    }

    private static bool HasInnerSeparator(string value)
    {
        for (var i = 1; i < value.Length - 1; i++)
        {
            if (IsSeparator(value[i]) && !char.IsWhiteSpace(value[i - 1]) && !char.IsWhiteSpace(value[i + 1]))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"(?<keyword>\b(?:library|collection|tag|saved search) )""(?<value>(?:[^""\\\r\n]|\\.)+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeywordValue();

    [GeneratedRegex(@"^(?:image|video|audio|application|text)/[a-z0-9.+-]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MimeType();

    [GeneratedRegex(@"<(?:file|folder|path|name|library|user|computer|app data|search text)(?: \d+)?>|%USERPROFILE%", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    private void AddPrefix(string? directory, PrefixKind kind, int index)
    {
        if (Normalize(directory) is { } prefix && !prefixes.Exists(entry => string.Equals(entry.Prefix, prefix, StringComparison.OrdinalIgnoreCase)))
        {
            prefixes.Add((prefix, kind, index));
        }
    }

    private void AddName(string? name, string? replacement)
    {
        var trimmed = name?.Trim();
        if (trimmed is null || trimmed.Length < MinimumNameLength || !trimmed.Any(char.IsLetter) || nameReplacements.ContainsKey(trimmed))
        {
            return;
        }

        nameReplacements[trimmed] = replacement ?? string.Empty;

        // The log writes a quote inside a value as \".
        if (trimmed.Contains('"', StringComparison.Ordinal))
        {
            nameReplacements.TryAdd(trimmed.Replace("\"", "\\\"", StringComparison.Ordinal), replacement ?? string.Empty);
        }
    }

    private string RedactPaths(string line, List<(int Start, int End)> written)
    {
        var output = new StringBuilder(line.Length);
        var i = 0;
        while (i < line.Length)
        {
            var c = line[i];
            if (c is '"' or '\'' && line.IndexOf(c, i + 1) is var close and > 0 && QuotedValue(line[(i + 1)..close], c) is { } replaced)
            {
                output.Append(c);
                written.Add((output.Length, output.Length + replaced.Length));
                output.Append(replaced).Append(c);
                i = close + 1;
                continue;
            }

            if (RootLength(line, i) is var root and > 0)
            {
                var end = UnquotedPathEnd(line, i, root);
                var tokenized = TokenizePath(line[i..end]);
                written.Add((output.Length, output.Length + tokenized.Length));
                output.Append(tokenized);
                i = end;
                continue;
            }

            output.Append(c);
            i++;
        }

        return output.ToString();
    }

    // The redacted value of a quoted string, or null to look inside it character by character.
    private string? QuotedValue(string value, char quote)
    {
        if (RootLength(value, 0) > 0)
        {
            return TokenizePath(value);
        }

        // Only the log's own quotes hold whole values; a single quote is just as often an apostrophe.
        if (quote != '"')
        {
            return null;
        }

        if (IsBareFileName(value))
        {
            return FileToken(value);
        }

        return IsRelativePath(value) ? Numbered(otherPaths, value, "path") : null;
    }

    // A path inside a library or folder, such as an item's "Italy/2024/IMG 1.jpg" or "Photos\Italy": it has a separator
    // between two parts, and either ends in a file or has no spaces. A URL or a MIME type such as "image/jpeg" is kept.
    private static bool IsRelativePath(string value)
    {
        if (!HasInnerSeparator(value) || value.Contains("://", StringComparison.Ordinal) || MimeType().IsMatch(value))
        {
            return false;
        }

        var last = value[(value.LastIndexOfAny(['\\', '/']) + 1)..];
        return !value.Any(char.IsWhiteSpace) || (ExtensionOf(last) is { } extension && FileExtensions.Contains(extension));
    }

    private int UnquotedPathEnd(string line, int start, int root)
    {
        var i = start + root;
        var lastSegment = i;
        while (i < line.Length)
        {
            // A segment starts with a character that isn't a space and runs to the next separator.
            if (char.IsWhiteSpace(line[i]) || EndsPath(line[i]))
            {
                break;
            }

            lastSegment = i;
            while (i < line.Length && !IsSeparator(line[i]) && !EndsPath(line[i]))
            {
                i++;
            }

            if (i < line.Length && IsSeparator(line[i]))
            {
                i++;
                continue;
            }

            break;
        }

        // The last part ends at its extension when it has one ("x.jpg failed"), else after it, without the
        // punctuation that follows a path in a sentence.
        var segment = line[lastSegment..i];
        var extensionEnd = LastExtensionEnd(segment);
        var end = extensionEnd > 0 ? lastSegment + extensionEnd : i;
        while (end > lastSegment && line[end - 1] is '.' or ',' or ';' or ')' or ']' or ' ' or '!')
        {
            end--;
        }

        return end == start + root ? i : end;
    }

    private static int LastExtensionEnd(string segment)
    {
        var best = 0;
        for (var dot = segment.IndexOf('.'); dot > 0; dot = segment.IndexOf('.', dot + 1))
        {
            var end = dot + 1;
            while (end < segment.Length && IsWordChar(segment[end]) && end - dot <= 10)
            {
                end++;
            }

            var length = end - dot - 1;
            var boundary = end == segment.Length || segment[end] is ' ' or ',' or ';' or ')' or ']' or '!' || (segment[end] == '.' && (end + 1 == segment.Length || segment[end + 1] == ' '));
            if (length is >= 1 and <= 10 && boundary && !char.IsWhiteSpace(segment[dot - 1]))
            {
                best = end;
            }
        }

        return best;
    }

    private string TokenizePath(string path)
    {
        var normalized = path.Replace('/', '\\');
        foreach (var (prefix, kind, index) in prefixes)
        {
            if (!normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || (normalized.Length > prefix.Length && normalized[prefix.Length] != '\\'))
            {
                continue;
            }

            var rest = path[prefix.Length..];
            return kind switch
            {
                PrefixKind.Library => (index == 0 ? "<library>" : $"<library {(index + 1).ToString(CultureInfo.InvariantCulture)}>") + TokenizeSegments(rest, LibraryEntries),
                PrefixKind.AppData => "<app data>" + rest,
                PrefixKind.Program => ReplaceUserProfile(path[..prefix.Length]) + rest,
                _ => "%USERPROFILE%" + TokenizeSegments(rest, WellKnownFolders),
            };
        }

        var root = RootLength(path, 0);
        return path[..root] + TokenizeSegments(path[root..], WellKnownFolders);
    }

    private string ReplaceUserProfile(string directory)
        => userProfile is not null && directory.Replace('/', '\\').StartsWith(userProfile, StringComparison.OrdinalIgnoreCase)
            ? "%USERPROFILE%" + directory[userProfile.Length..]
            : directory;

    private string TokenizeSegments(string rest, HashSet<string> kept)
    {
        var output = new StringBuilder(rest.Length);
        var i = 0;
        while (i < rest.Length)
        {
            if (IsSeparator(rest[i]))
            {
                output.Append(rest[i]);
                i++;
                continue;
            }

            var end = i;
            while (end < rest.Length && !IsSeparator(rest[end]))
            {
                end++;
            }

            var segment = rest[i..end];
            var isLast = end == rest.Length;
            output.Append(
                kept.Contains(segment) ? segment
                : isLast && ExtensionOf(segment) is not null ? FileToken(segment)
                : Numbered(folders, segment, "folder"));
            i = end;
        }

        return output.ToString();
    }

    private string FileToken(string name) => Numbered(files, name, "file") + ExtensionOf(name);

    private string NameToken(string name)
    {
        if (nameReplacements.TryGetValue(name.Trim(), out var replacement) && replacement.Length > 0)
        {
            return replacement;
        }

        return Numbered(maskedNames, name.Trim(), "name");
    }

    private static string Numbered(Dictionary<string, int> numbers, string key, string kind)
    {
        if (!numbers.TryGetValue(key, out var number))
        {
            number = numbers.Count + 1;
            numbers[key] = number;
        }

        return $"<{kind} {number.ToString(CultureInfo.InvariantCulture)}>";
    }

    private string RedactNames(string line, List<(int Start, int End)> written)
    {
        if (names is null)
        {
            return line;
        }

        // The time, level and source of a log entry are the app's own: a tag named "Shell" mustn't mask them.
        var start = 0;
        if (line.StartsWith("   at ", StringComparison.Ordinal))
        {
            // A stack frame names the app's own types; the paths in it are already redacted.
            return line;
        }

        if (line.Length > 30 && line[30] == ' ' && line.IndexOf("] ", 30, StringComparison.Ordinal) is var level and > 0
            && line.IndexOf(": ", level, StringComparison.Ordinal) is var source and > 0)
        {
            start = source + 2;
        }

        var output = new StringBuilder(line.Length);
        output.Append(line, 0, start);
        var position = start;
        try
        {
            var kept = Placeholder().Matches(line, start).Select(match => (Start: match.Index, End: match.Index + match.Length))
                .Concat(written)
                .Where(span => span.End > start)
                .OrderBy(span => span.Start);
            foreach (var (spanStart, spanEnd) in kept)
            {
                if (spanEnd <= position)
                {
                    continue;
                }

                var from = Math.Max(spanStart, position);
                output.Append(MaskNames(line[position..from])).Append(line, from, spanEnd - from);
                position = spanEnd;
            }

            output.Append(MaskNames(line[position..]));
            return output.ToString();
        }
        catch (RegexMatchTimeoutException)
        {
            // Better no line than a line with a name in it.
            return line[..start] + "<line removed>";
        }
    }

    private string MaskNames(string text) => text.Length == 0 ? text : names!.Replace(text, match => NameToken(match.Value));
}
