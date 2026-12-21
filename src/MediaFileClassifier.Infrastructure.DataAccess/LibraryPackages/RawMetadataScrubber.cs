using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

/// <summary>
/// Removes absolute machine paths from the raw metadata JSON before it goes into a package (D074; user's choice,
/// 2026-12-20: key list plus a value check). The E03-S03 extractors read streams, so their dumps normally hold no
/// paths; this is the safeguard.
/// </summary>
internal static partial class RawMetadataScrubber
{
    /// <summary>
    /// Keys that hold a file's location in metadata dumps, removed at any depth whatever their value.
    /// </summary>
    public static readonly IReadOnlySet<string> PathKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "SourceFile",
        "Directory",
        "FileName",
        "FilePath",
        "Path",
        "FullPath",
        "FileSource",
    };

    /// <summary>
    /// Tells whether a text contains an absolute path: a drive path (<c>C:\…</c>, <c>C:/…</c>), a UNC path
    /// (<c>\\server\…</c>) or a rooted Unix path with at least two segments (<c>/home/…</c>).
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>Whether it contains one.</returns>
    public static bool ContainsAbsolutePath(string? text) => text is not null && AbsolutePath().IsMatch(text);

    /// <summary>
    /// Returns the JSON without path keys and without string values that contain an absolute path. An array element
    /// that is such a string is removed.
    /// </summary>
    /// <param name="json">The raw metadata JSON.</param>
    /// <returns>The scrubbed JSON; <see langword="null"/> when the input is null, or isn't JSON and holds a path.</returns>
    public static string? Scrub(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return json;
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            // Not JSON: keep it only when it holds no path.
            return ContainsAbsolutePath(json) ? null : json;
        }

        return Clean(root) ? null : root?.ToJsonString();
    }

    // Cleans a node in place; returns true when the node itself must go.
    private static bool Clean(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var property in obj.ToList())
                {
                    if (PathKeys.Contains(property.Key) || Clean(property.Value))
                    {
                        obj.Remove(property.Key);
                    }
                }

                return false;
            case JsonArray array:
                for (var i = array.Count - 1; i >= 0; i--)
                {
                    if (Clean(array[i]))
                    {
                        array.RemoveAt(i);
                    }
                }

                return false;
            case JsonValue value when value.TryGetValue<string>(out var text):
                return ContainsAbsolutePath(text);
            default:
                return false;
        }
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Za-z]:[\\/]|\\\\[^\\\s]+\\|(?:^|[\s""'(=,;])/[^/\s]+/", RegexOptions.CultureInvariant)]
    private static partial Regex AbsolutePath();
}
