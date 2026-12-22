using System.Text.Json;
using System.Text.Json.Nodes;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;

namespace MediaFileClassifier.UseCases.LibraryPackages.ImportPackage;

/// <summary>
/// Rewrites the filters of an imported saved search for the library: folder and collection IDs become the library's, and
/// values that aren't in the library are dropped. It works on the stored JSON, so filters this app doesn't know stay.
/// </summary>
public static class PackageFilterMapper
{
    private const string FolderFilter = "folder";
    private const string CollectionFilter = "collection";

    /// <summary>
    /// Maps a saved search's filters.
    /// </summary>
    /// <param name="filtersJson">The filter state as stored in the package.</param>
    /// <param name="folders">Where the package's folders are in the library.</param>
    /// <param name="collections">The library's collection ID by the package's.</param>
    /// <returns>The filters, the same string when nothing changed, and how many values were dropped.</returns>
    public static PackageFilterMapping Map(string filtersJson, PackageFolderMap folders, IReadOnlyDictionary<Guid, Guid> collections)
    {
        ArgumentNullException.ThrowIfNull(filtersJson);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(collections);

        try
        {
            return JsonNode.Parse(filtersJson) is JsonObject root && root["filters"] is JsonArray filters
                ? Map(filtersJson, root, filters, folders, collections)
                : new(filtersJson, 0);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException)
        {
            // Unreadable (also a property twice or broken text): the app shows no filters for it, here as in the source library.
            return new(filtersJson, 0);
        }
    }

    private static PackageFilterMapping Map(string filtersJson, JsonObject root, JsonArray filters, PackageFolderMap folders, IReadOnlyDictionary<Guid, Guid> collections)
    {
        var changed = false;
        var dropped = 0;
        for (var i = filters.Count - 1; i >= 0; i--)
        {
            if (filters[i] is not JsonObject filter || Text(filter["id"]) is not { } id || filter["value"] is not JsonObject value)
            {
                continue;
            }

            var (name, mapped, lost) = id switch
            {
                FolderFilter => MapFolders(value, folders),
                CollectionFilter => MapCollections(value, collections),
                _ => default,
            };
            if (mapped is null)
            {
                continue;
            }

            dropped += lost;
            if (mapped.Count == 0)
            {
                if (lost > 0)
                {
                    filters.RemoveAt(i);
                    changed = true;
                }

                continue;
            }

            if (!mapped.SequenceEqual(Texts(value[name])!, StringComparer.Ordinal))
            {
                value[name] = new JsonArray([.. mapped.Select(entry => (JsonNode)entry)]);
                changed = true;
            }
        }

        if (!changed)
        {
            return new(filtersJson, dropped);
        }

        return new(filters.Count == 0 ? null : root.ToJsonString(), dropped);
    }

    private static (string Name, IReadOnlyList<string>? Mapped, int Dropped) MapFolders(JsonObject value, PackageFolderMap folders)
    {
        const string Name = "folders";
        if (Texts(value[Name]) is not { } entries)
        {
            return default;
        }

        var includeSubfolders = value["includeSubfolders"] is JsonValue flag && flag.TryGetValue<bool>(out var include) && include;
        var stored = new FolderValue(entries, includeSubfolders);
        var result = folders.Map(stored);
        var mapped = result.Value?.Folders ?? [];

        // The same folders in another order or spelling aren't a change.
        return (Name, mapped.SequenceEqual(stored.Folders, StringComparer.Ordinal) ? entries : mapped, result.Dropped);
    }

    private static (string Name, IReadOnlyList<string>? Mapped, int Dropped) MapCollections(JsonObject value, IReadOnlyDictionary<Guid, Guid> collections)
    {
        const string Name = "values";
        if (Texts(value[Name]) is not { } entries)
        {
            return default;
        }

        var mapped = new List<string>(entries.Count);
        foreach (var entry in entries)
        {
            if (Guid.TryParse(SubOptionValue.Of(entry), out var id) && collections.TryGetValue(id, out var target))
            {
                var text = target == id ? SubOptionValue.Of(entry) : target.ToString();
                mapped.Add(SubOptionValue.Includes(entry) ? SubOptionValue.With(text) : text);
            }
        }

        return (Name, [.. mapped.Distinct(StringComparer.Ordinal)], entries.Count - mapped.Count);
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    // Null when it isn't an array of texts, which the app can't read either.
    private static List<string>? Texts(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return null;
        }

        var texts = array.Select(Text).ToList();
        return texts.Contains(null) ? null : [.. texts.OfType<string>()];
    }
}
