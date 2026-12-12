using System.Text.Json;
using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;

namespace MediaFileClassifier.Infrastructure.AI.Models;

/// <summary>
/// The model catalogue published in the app's repository, which can move a file to a new URL without an app release
/// (E19-S03-T01).
/// </summary>
/// <remarks>
/// The published catalogue is hash-locked: it can only change the URL of a file whose size and SHA-256 the embedded
/// catalogue already names, and only to an https URL on a publisher's host. So a changed or tampered published file
/// can't make the app install anything the embedded catalogue doesn't vouch for. New models and versions still need
/// an app release. The published catalogue applies only when its revision is newer than the embedded one, so an app
/// release that fixes the URL itself wins over an older cached copy.
/// </remarks>
internal static class PublishedModelCatalog
{
    /// <summary>
    /// Name of the cached copy in the app's cache folder.
    /// </summary>
    public const string CacheFileName = "model-catalog.json";

    /// <summary>
    /// The largest published catalogue the app accepts, in bytes.
    /// </summary>
    public const int MaxSize = 1024 * 1024;

    /// <summary>
    /// Where the published catalogue is fetched from: the catalogue on the repository's <c>main</c> branch.
    /// </summary>
    public static readonly Uri Url = new("https://raw.githubusercontent.com/Raynir/media-file-classifier/main/catalog/model-catalog.json");

    /// <summary>
    /// The publishers' hosts a published URL may point at, with their subdomains (D030).
    /// </summary>
    private static readonly string[] AllowedHosts = ["huggingface.co", "modelscope.cn"];

    /// <summary>
    /// Reads a published catalogue: its revision and, for every file it lists with a valid size, SHA-256 and allowed
    /// URL, that URL keyed by size and hash. Anything else in the file is ignored, so a newer catalogue format can
    /// still move URLs for older apps.
    /// </summary>
    /// <param name="json">The published catalogue.</param>
    /// <param name="catalog">The revision and URLs.</param>
    /// <returns><c>true</c> if the file is a catalogue with a revision.</returns>
    public static bool TryParse(string json, out (int Revision, IReadOnlyDictionary<(long Size, string Sha256), Uri> Urls) catalog)
    {
        catalog = default;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("revision", out var revisionElement)
                || revisionElement.ValueKind != JsonValueKind.Number
                || !revisionElement.TryGetInt32(out var revision)
                || !root.TryGetProperty("models", out var models)
                || models.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var urls = new Dictionary<(long, string), Uri>();
            foreach (var file in Files(models))
            {
                if (TryReadFile(file, out var key, out var url))
                {
                    urls.TryAdd(key, url);
                }
            }

            catalog = (revision, urls);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Moves the embedded catalogue's files to the URLs a newer published catalogue gives the same size and hash.
    /// </summary>
    /// <param name="entries">The embedded catalogue's entries.</param>
    /// <param name="urls">The published URLs, by size and hash.</param>
    /// <param name="changed">Receives each file whose URL changed.</param>
    /// <returns>The entries with the new URLs.</returns>
    public static IReadOnlyList<ModelCatalogEntry> Apply(
        IReadOnlyList<ModelCatalogEntry> entries,
        IReadOnlyDictionary<(long Size, string Sha256), Uri> urls,
        Action<ModelCatalogFile, Uri> changed)
    {
        return [.. entries.Select(entry => entry with { Tiers = [.. entry.Tiers.Select(tier => tier with { Files = [.. tier.Files.Select(Move)] })] })];

        ModelCatalogFile Move(ModelCatalogFile file)
        {
            if (urls.TryGetValue((file.Size, file.Sha256.ToLowerInvariant()), out var url) && url != file.Url)
            {
                changed(file, url);
                return file with { Url = url };
            }

            return file;
        }
    }

    /// <summary>
    /// Gets whether a URL may be used for a model file: https on a publisher's host.
    /// </summary>
    /// <param name="url">The URL.</param>
    /// <returns><c>true</c> if it's allowed.</returns>
    internal static bool IsAllowed(Uri url) =>
        url.IsAbsoluteUri
        && url.Scheme == Uri.UriSchemeHttps
        && url.IsDefaultPort
        && string.IsNullOrEmpty(url.UserInfo)
        && AllowedHosts.Any(host => url.Host.Equals(host, StringComparison.OrdinalIgnoreCase) || url.Host.EndsWith("." + host, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<JsonElement> Files(JsonElement models) =>
        models.EnumerateArray()
            .Where(model => model.ValueKind == JsonValueKind.Object && model.TryGetProperty("tiers", out var tiers) && tiers.ValueKind == JsonValueKind.Array)
            .SelectMany(model => model.GetProperty("tiers").EnumerateArray())
            .Where(tier => tier.ValueKind == JsonValueKind.Object && tier.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
            .SelectMany(tier => tier.GetProperty("files").EnumerateArray());

    private static bool TryReadFile(JsonElement file, out (long Size, string Sha256) key, out Uri url)
    {
        key = default;
        url = null!;
        if (file.ValueKind != JsonValueKind.Object
            || !file.TryGetProperty("size", out var sizeElement) || sizeElement.ValueKind != JsonValueKind.Number || !sizeElement.TryGetInt64(out var size) || size <= 0
            || !file.TryGetProperty("sha256", out var hashElement) || hashElement.ValueKind != JsonValueKind.String
            || !file.TryGetProperty("url", out var urlElement) || urlElement.ValueKind != JsonValueKind.String
            || !Uri.TryCreate(urlElement.GetString(), UriKind.Absolute, out var parsed)
            || !IsAllowed(parsed))
        {
            return false;
        }

        var hash = hashElement.GetString()!;
        if (hash.Length != 64 || !hash.All(char.IsAsciiHexDigit))
        {
            return false;
        }

        key = (size, hash.ToLowerInvariant());
        url = parsed;
        return true;
    }
}
