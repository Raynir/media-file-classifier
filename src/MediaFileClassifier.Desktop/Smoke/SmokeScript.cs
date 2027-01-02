#if DEBUG
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Avalonia.Input;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Libraries.ScheduledBackups;

namespace MediaFileClassifier.Desktop.Smoke;

/// <summary>
/// One step of a smoke script: a verb and the rest of its line (MFC-1006).
/// </summary>
/// <param name="Line">Line number in the script, from 1.</param>
/// <param name="Verb">The verb, e.g. <c>select</c>.</param>
/// <param name="Argument">The rest of the line, trimmed, with surrounding double quotes removed.</param>
/// <param name="Timeout">For <c>wait-for</c> and <c>library</c>: how long to wait.</param>
internal sealed record SmokeStep(int Line, string Verb, string Argument, TimeSpan Timeout)
{
    /// <summary>
    /// Gets the step as written, for the report.
    /// </summary>
    public string Text => Argument.Length == 0 ? Verb : $"{Verb} {Argument}";
}

/// <summary>
/// Parses a smoke script: one step per line, <c>#</c> starts a comment line, blank lines are skipped.
/// See <c>docs/testing.md</c> for the steps.
/// </summary>
internal static class SmokeScript
{
    /// <summary>
    /// The default time a <c>wait-for</c> step waits.
    /// </summary>
    public static readonly TimeSpan DefaultWaitTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The default time <c>library sample</c> waits for the scan and thumbnails.
    /// </summary>
    public static readonly TimeSpan DefaultLibraryTimeout = TimeSpan.FromMinutes(2);

    private static readonly HashSet<string> Verbs = new(StringComparer.Ordinal)
    {
        "library", "window", "select", "command", "focus", "scroll-to", "key", "type", "wait", "wait-for", "shot", "seed-keyframes", "seed-analyzed", "seed-transcript", "details-tab", "seed-match", "seed-review", "seed-confidence", "choose-keyframe", "click-match-row", "capability", "setting", "start", "dialog-click", "dialog-type", "dialog-key", "popup-key", "popup-type", "popup-shot", "dialog-focus", "dialog-shot", "dialog-size",
        "damage-library", "unplug-folder", "plug-folder", "allow-error", "import-files", "dialog-select", "drag-over", "drop", "seed-activity", "seed-crash", "seed-duplicates", "seed-visual-duplicates", "seed-custom-fields",
        "folder-mode", "overdue-backup", "expect-backups", "backup-folder", "swap-drive", "nav", "dialog-scroll", "seed-runs", "seed-history", "drop-on", "drop-collection", "drop-collection-refused", "expand", "entry-action", "main-menu", "context-menu", "drop-reorder", "force-busy", "gallery", "save-as", "open-file", "block-backups", "activate-search-model", "describe", "exclude", "add-copy", "pointer", "notify", "hide-window", "show-window",
    };

    /// <summary>
    /// Parses a script.
    /// </summary>
    /// <param name="lines">The script's lines.</param>
    /// <returns>The steps.</returns>
    /// <exception cref="FormatException">A line isn't a valid step; the message names the line.</exception>
    public static IReadOnlyList<SmokeStep> Parse(IEnumerable<string> lines)
    {
        var steps = new List<SmokeStep>();
        var number = 0;
        foreach (var raw in lines)
        {
            number++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var space = line.IndexOf(' ', StringComparison.Ordinal);
            var verb = space < 0 ? line : line[..space];
            var argument = space < 0 ? string.Empty : Unquote(line[(space + 1)..].Trim());
            if (!Verbs.Contains(verb))
            {
                throw new FormatException($"Line {number}: unknown step '{verb}'.");
            }

            steps.Add(Validate(new SmokeStep(number, verb, argument, verb == "library" ? DefaultLibraryTimeout : DefaultWaitTimeout)));
        }

        return steps;
    }

    /// <summary>
    /// Parses a duration such as <c>500ms</c>, <c>2s</c> or <c>1.5s</c>.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="duration">The duration.</param>
    /// <returns>Whether the text is a duration.</returns>
    public static bool TryParseDuration(string text, out TimeSpan duration)
    {
        duration = default;
        var (number, scale) = text.EndsWith("ms", StringComparison.Ordinal) ? (text[..^2], 1.0)
            : text.EndsWith('s') ? (text[..^1], 1000.0)
            : (string.Empty, 0.0);
        if (scale == 0 || !double.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }

        duration = TimeSpan.FromMilliseconds(value * scale);
        return true;
    }

    /// <summary>
    /// Splits a <c>wait-for</c> or <c>library</c> argument into its words and an optional trailing timeout.
    /// </summary>
    /// <param name="argument">The argument.</param>
    /// <param name="timeout">The timeout, if the last word is a duration.</param>
    /// <returns>The words before the timeout.</returns>
    public static string[] SplitTimeout(string argument, out TimeSpan? timeout)
    {
        var words = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        timeout = null;
        if (words.Length > 1 && TryParseDuration(words[^1], out var parsed))
        {
            timeout = parsed;
            return words[..^1];
        }

        return words;
    }

    private static SmokeStep Validate(SmokeStep step)
    {
        string? error;
        switch (step.Verb)
        {
            case "library":
                var library = SplitTimeout(step.Argument, out var libraryTimeout);
                step = step with { Timeout = libraryTimeout ?? step.Timeout };
                error = library is ["sample"] || (library.Length >= 2 && library[0] is ("open" or "switch"))
                    || (library is ["import", var files] && int.TryParse(files, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                    ? null
                    : "expected 'library sample', 'library open <folder>', 'library import <n>' or 'library switch <name>'";
                break;
            case "notify":
                error = TryParseNotification(step.Argument, out _)
                    ? null
                    : "expected 'info|success|warning|error <text>', with an optional ' | <command> <button>'";
                break;
            case "window":
            case "dialog-size":
                error = TryParseSize(step.Argument, out _, out _) ? null : "expected a size such as 1400x900";
                break;
            case "wait":
                error = TryParseDuration(step.Argument, out _) ? null : "expected a duration such as 500ms or 2s";
                break;
            case "wait-for":
                var words = SplitTimeout(step.Argument, out var timeout);
                step = step with { Timeout = timeout ?? step.Timeout };
                error = words switch
                {
                    ["idle"] => null,
                    ["items", var count] when int.TryParse(count, CultureInfo.InvariantCulture, out _) => null,
                    ["visible" or "hidden" or "dialog-visible", _] => null,
                    ["dialog" or "no-dialog" or "popup" or "no-popup"] => null,
                    _ => "expected 'idle', 'items <count>', 'visible <control>', 'hidden <control>', 'dialog-visible <control>', 'dialog' or 'no-dialog', then an optional timeout",
                };
                break;
            case "click-match-row":
                error = string.IsNullOrWhiteSpace(step.Argument) ? "expected the row's label, e.g. Description" : null;
                break;
            case "choose-keyframe":
                error = int.TryParse(step.Argument, CultureInfo.InvariantCulture, out var number) && number >= 1
                    ? null
                    : "expected the keyframe's number in the strip, from 1";
                break;
            case "capability":
                error = step.Argument is "video-playback on" or "video-playback off" or "heic on" or "heic off" or "avif on" or "avif off"
                    ? null
                    : "expected 'video-playback', 'heic' or 'avif', then 'on' or 'off'";
                break;
            case "setting":
                error = step.Argument.Contains(' ', StringComparison.Ordinal) ? null : "expected a setting key and a value, e.g. 'appearance.showFileNames false'";
                break;
            case "folder-mode":
                error = Enum.TryParse<MonitoringMode>(step.Argument, ignoreCase: false, out var mode) && Enum.IsDefined(mode)
                    ? null
                    : "expected Auto, Watch, Poll or Manual";
                break;
            case "dialog-focus":
                error = step.Argument.Length > 0 ? null : "expected a control name";
                break;
            case "overdue-backup":
                error = step.Argument.Split(' ') is [var interval, var keep]
                    && Enum.TryParse<BackupInterval>(interval, out var every) && Enum.IsDefined(every)
                    && int.TryParse(keep, NumberStyles.None, CultureInfo.InvariantCulture, out _)
                    ? null
                    : "expected Daily, Weekly or Monthly and how many to keep, e.g. 'Daily 2'";
                break;
            case "expect-backups":
                error = step.Argument.Split(' ') is [var automatic, var manual]
                    && int.TryParse(automatic, NumberStyles.None, CultureInfo.InvariantCulture, out _)
                    && int.TryParse(manual, NumberStyles.None, CultureInfo.InvariantCulture, out _)
                    ? null
                    : "expected the number of automatic and of manual backups, e.g. '2 1'";
                break;
            case "backup-folder":
                error = step.Argument.Length > 0 ? null : "expected a folder, or 'default'";
                break;
            case "main-menu" or "context-menu":
                error = step.Argument.Length > 0 ? null : "expected a menu group such as library, a control or a navigation entry, or 'close'";
                break;
            case "nav":
                error = step.Argument.Length > 0 ? null : "expected a navigation entry key, e.g. duplicates";
                break;
            case "seed-runs":
                error = step.Argument.StartsWith("differ ", StringComparison.Ordinal) || step.Argument.StartsWith("agree ", StringComparison.Ordinal)
                    || step.Argument.StartsWith("staged ", StringComparison.Ordinal)
                    ? null
                    : "expected differ, agree or staged, then a file name, e.g. 'differ jpeg-exif.jpg'";
                break;
            case "seed-history":
                error = step.Argument.Split(' ', 3) is [var edits, var days, _] && int.TryParse(edits, out var seeded) && seeded > 0 && int.TryParse(days, out var age) && age >= 0
                    ? null
                    : "expected a number of edits, their age in days and a file name, e.g. '60 100 jpeg-exif.jpg'";
                break;
            case "key" or "dialog-key" or "popup-key":
                error = TryParseKey(step.Argument, out _) ? null : "expected a key such as Space, Right, Ctrl+2 or Ctrl+Shift+F";
                break;
            case "pointer":
                error = step.Argument.Split(' ', StringSplitOptions.RemoveEmptyEntries) is ["down" or "move" or "up" or "hover", _, var x, var y, ..] parts && parts.Length <= 5
                    && double.TryParse(x, CultureInfo.InvariantCulture, out _) && double.TryParse(y, CultureInfo.InvariantCulture, out _)
                    && (parts.Length == 4 || parts[4] is "Ctrl" or "Shift")
                    ? null
                    : "expected down, move or up, a control, x and y from its top left corner, and Ctrl or Shift, e.g. 'down Scroller 4 4 Ctrl'";
                break;
            case "damage-library" or "unplug-folder" or "plug-folder" or "seed-activity" or "seed-crash" or "seed-duplicates" or "seed-visual-duplicates" or "seed-custom-fields" or "swap-drive" or "activate-search-model" or "block-backups" or "hide-window" or "show-window":
                error = step.Argument.Length == 0 ? null : "expected no argument";
                break;
            case "shot" or "dialog-shot":
                error = step.Argument.Length == 0 || step.Argument.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                    ? "expected a file name without an extension"
                    : null;
                break;
            default:
                error = step.Argument.Length == 0 ? "expected an argument" : null;
                break;
        }

        return error is null ? step : throw new FormatException($"Line {step.Line}: '{step.Text}': {error}.");
    }

    /// <summary>
    /// Parses the argument of <c>notify</c>, e.g. <c>error Import failed | view.toggle-status-bar Show</c>. An
    /// informational one is a direct answer; the others are kept in the notification history.
    /// </summary>
    /// <param name="text">The argument.</param>
    /// <param name="notification">The notification.</param>
    /// <returns>Whether the argument is one.</returns>
    public static bool TryParseNotification(string text, out Notification? notification)
    {
        notification = null;
        var parts = text.Split(" | ", 2);
        var words = parts[0].Split(' ', 2);
        if (words.Length < 2 || !Enum.TryParse<NotificationSeverity>(words[0], ignoreCase: true, out var severity))
        {
            return false;
        }

        NotificationAction? action = null;
        if (parts.Length == 2)
        {
            var button = parts[1].Split(' ', 2);
            if (button.Length < 2)
            {
                return false;
            }

            action = new NotificationAction(button[1], button[0]) { IsLasting = true };
        }

        notification = new Notification(words[1], severity, action) { Kept = severity != NotificationSeverity.Info };
        return true;
    }

    /// <summary>
    /// Parses a window size such as <c>1400x900</c>.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="width">The width.</param>
    /// <param name="height">The height.</param>
    /// <returns>Whether the text is a size.</returns>
    public static bool TryParseSize(string text, out int width, out int height)
    {
        width = height = 0;
        var parts = text.Split('x');
        return parts.Length == 2
            && int.TryParse(parts[0], CultureInfo.InvariantCulture, out width)
            && int.TryParse(parts[1], CultureInfo.InvariantCulture, out height)
            && width > 0 && height > 0;
    }

    /// <summary>
    /// Parses a key gesture such as <c>Space</c> or <c>Ctrl+2</c>.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="gesture">The gesture.</param>
    /// <returns>Whether the text is a gesture.</returns>
    public static bool TryParseKey(string text, [NotNullWhen(true)] out KeyGesture? gesture)
    {
        // KeyGesture.Parse reads a bare digit as the enum's number, so "2" would be Key.Back.
        var plus = text.LastIndexOf('+');
        var key = text[(plus + 1)..];
        try
        {
            gesture = KeyGesture.Parse(key is [>= '0' and <= '9'] ? $"{text[..(plus + 1)]}D{key}" : text);
            return gesture.Key != Key.None;
        }
        catch (ArgumentException)
        {
            gesture = null;
            return false;
        }
    }

    private static string Unquote(string text)
        => text.Length >= 2 && text[0] == '"' && text[^1] == '"' ? text[1..^1] : text;
}
#endif
