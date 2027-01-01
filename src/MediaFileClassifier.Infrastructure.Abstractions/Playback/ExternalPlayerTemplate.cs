using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;

namespace MediaFileClassifier.Infrastructure.Abstractions.Playback;

/// <summary>
/// The argument template of an external player (E14-S10): <c>--start-time={seconds} {file}</c>.
/// </summary>
/// <remarks>
/// A template is split into arguments <b>before</b> the placeholders are filled in, so whatever a file is called, it
/// stays inside the argument that names it and can never add one (D1377). Arguments are separated by white space; double
/// quotes keep text with spaces together and are not part of the argument.
/// </remarks>
public static partial class ExternalPlayerTemplate
{
    /// <summary>The video's full path.</summary>
    public const string FilePlaceholder = "{file}";

    /// <summary>The time in whole seconds, e.g. <c>84</c>.</summary>
    public const string SecondsPlaceholder = "{seconds}";

    /// <summary>The time as <c>00:01:24</c>.</summary>
    public const string TimePlaceholder = "{time}";

    /// <summary>
    /// Gets the arguments of a player the app knows, or <see langword="null"/> for the default app and a custom player.
    /// </summary>
    /// <param name="kind">The player.</param>
    /// <returns>The template.</returns>
    public static string? Preset(VideoPlayerKind kind) => kind switch
    {
        VideoPlayerKind.Vlc => "--no-one-instance --start-time={seconds} {file}",
        VideoPlayerKind.Mpv => "--start={seconds} -- {file}",
        VideoPlayerKind.Mpchc => "{file} /startpos {time}",
        _ => null,
    };

    /// <summary>
    /// Checks a template the user typed.
    /// </summary>
    /// <param name="template">The template.</param>
    /// <returns>What is wrong with it, if anything.</returns>
    public static ExternalPlayerTemplateCheck Check(string template)
    {
        ArgumentNullException.ThrowIfNull(template);

        if (Split(template) is not { } arguments)
        {
            return new(ExternalPlayerTemplateProblem.UnbalancedQuotes);
        }

        var placeholders = arguments.SelectMany(argument => Placeholder().Matches(argument)).Select(match => match.Value).ToList();
        if (placeholders.FirstOrDefault(value => value is not (FilePlaceholder or SecondsPlaceholder or TimePlaceholder)) is { } unknown)
        {
            return new(ExternalPlayerTemplateProblem.UnknownPlaceholder, unknown);
        }

        if (!placeholders.Contains(FilePlaceholder))
        {
            return new(ExternalPlayerTemplateProblem.MissingFile);
        }

        return new(ExternalPlayerTemplateProblem.None)
        {
            HasTime = placeholders.Contains(SecondsPlaceholder) || placeholders.Contains(TimePlaceholder),
        };
    }

    /// <summary>
    /// Splits a template into its arguments.
    /// </summary>
    /// <param name="template">The template.</param>
    /// <returns>The arguments, or <see langword="null"/> when a quotation mark is missing.</returns>
    public static IReadOnlyList<string>? Split(string template)
    {
        ArgumentNullException.ThrowIfNull(template);

        var arguments = new List<string>();
        var argument = new StringBuilder();
        var inArgument = false;
        var quoted = false;
        foreach (var character in template)
        {
            if (character == '"')
            {
                quoted = !quoted;
                inArgument = true;
            }
            else if (char.IsWhiteSpace(character) && !quoted)
            {
                if (inArgument)
                {
                    arguments.Add(argument.ToString());
                    argument.Clear();
                    inArgument = false;
                }
            }
            else
            {
                argument.Append(character);
                inArgument = true;
            }
        }

        if (inArgument)
        {
            arguments.Add(argument.ToString());
        }

        return quoted ? null : arguments;
    }

    /// <summary>
    /// Makes the arguments to start a player with. Every placeholder is replaced once, so a file name that holds one
    /// stays as it is.
    /// </summary>
    /// <param name="template">A template that <see cref="Check"/> accepts.</param>
    /// <param name="filePath">The video's full path.</param>
    /// <param name="start">Where to start; rounded down to whole seconds.</param>
    /// <returns>The arguments, one per entry.</returns>
    /// <exception cref="ArgumentException">A quotation mark is missing, or there is no <c>{file}</c>.</exception>
    public static IReadOnlyList<string> Fill(string template, string filePath, TimeSpan start)
    {
        ArgumentException.ThrowIfNullOrEmpty(filePath);

        if (Check(template).Problem != ExternalPlayerTemplateProblem.None)
        {
            throw new ArgumentException("The player's arguments aren't valid.", nameof(template));
        }

        var seconds = Math.Max(0, (long)Math.Floor(start.TotalSeconds));
        var time = string.Create(CultureInfo.InvariantCulture, $"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}");
        return [.. Split(template)!.Select(argument => Placeholder().Replace(argument, match => match.Value switch
        {
            FilePlaceholder => filePath,
            SecondsPlaceholder => seconds.ToString(CultureInfo.InvariantCulture),
            _ => time,
        }))];
    }

    [GeneratedRegex(@"\{[^{}]*\}")]
    private static partial Regex Placeholder();
}
