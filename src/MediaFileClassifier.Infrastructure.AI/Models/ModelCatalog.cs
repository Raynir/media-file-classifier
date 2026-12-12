using System.Text.Json;
using System.Text.Json.Serialization;
using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.AI.Models;

/// <summary>
/// The model catalogue that ships with the app, read from the embedded <c>model-catalog.json</c> (E06-S12-T01), with
/// the URLs a newer published catalogue moves (E19-S03-T01, <see cref="PublishedModelCatalog"/>).
/// </summary>
/// <remarks>
/// URLs are pinned to a publisher's revision, so a file's hash never changes under the app. The catalogue is checked
/// when it loads: a malformed entry is a build mistake, and the app fails at startup rather than when a user downloads.
/// The cached published catalogue is read once, here, so the entries never change while the app runs;
/// <see cref="ModelCatalogUpdater"/> refreshes the cache for the next start.
/// </remarks>
public sealed partial class ModelCatalog : IModelCatalog
{
    /// <summary>
    /// Name of the embedded resource.
    /// </summary>
    internal const string ResourceName = "MediaFileClassifier.Infrastructure.AI.Models.model-catalog.json";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>
    /// Initializes a new instance of the <see cref="ModelCatalog"/> class from the embedded catalogue.
    /// </summary>
    public ModelCatalog()
        : this(ReadEmbedded())
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ModelCatalog"/> class from the embedded catalogue and the cached
    /// published catalogue, if there is one.
    /// </summary>
    /// <param name="appPaths">Where the app keeps its cache.</param>
    /// <param name="logger">Logger.</param>
    public ModelCatalog(IAppPaths appPaths, ILogger<ModelCatalog> logger)
        : this(ReadEmbedded(), ReadCached(appPaths, logger), logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ModelCatalog"/> class from catalogue JSON.
    /// </summary>
    /// <param name="json">The catalogue.</param>
    /// <exception cref="InvalidDataException">The catalogue is malformed.</exception>
    internal ModelCatalog(string json)
        : this(json, null, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ModelCatalog"/> class from catalogue JSON and a published
    /// catalogue.
    /// </summary>
    /// <param name="json">The catalogue.</param>
    /// <param name="publishedJson">The published catalogue, or <see langword="null"/>.</param>
    /// <param name="logger">Logger, or <see langword="null"/>.</param>
    /// <exception cref="InvalidDataException">The catalogue is malformed.</exception>
    internal ModelCatalog(string json, string? publishedJson, ILogger? logger)
    {
        var log = logger ?? NullLogger.Instance;
        CatalogDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<CatalogDocument>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The model catalogue isn't valid: {ex.Message}", ex);
        }

        var entries = document?.Models ?? throw new InvalidDataException("The model catalogue is empty.");
        Validate(entries);
        Revision = document.Revision;
        Entries = publishedJson is null ? entries : ApplyPublished(entries, publishedJson, log);
    }

    /// <summary>
    /// Gets the catalogue's revision: the embedded one's, or the published one's when it applies.
    /// </summary>
    internal int Revision { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<ModelCatalogEntry> Entries { get; }

    /// <inheritdoc />
    public ModelCatalogEntry? Find(string modelId) =>
        Entries.FirstOrDefault(entry => string.Equals(entry.ModelId, modelId, StringComparison.Ordinal));

    /// <inheritdoc />
    public ModelCatalogEntry? GetDefault(ModelPurpose purpose) => Entries.FirstOrDefault(entry => entry.Purpose == purpose);

    private static string? ReadCached(IAppPaths appPaths, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(appPaths);
        var path = Path.Combine(appPaths.CacheDirectory, PublishedModelCatalog.CacheFileName);
        try
        {
            return File.Exists(path) && new FileInfo(path).Length <= PublishedModelCatalog.MaxSize ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogCacheUnreadable(logger, ex, path);
            return null;
        }
    }

    private IReadOnlyList<ModelCatalogEntry> ApplyPublished(IReadOnlyList<ModelCatalogEntry> entries, string publishedJson, ILogger logger)
    {
        if (!PublishedModelCatalog.TryParse(publishedJson, out var published))
        {
            LogPublishedInvalid(logger);
            return entries;
        }

        if (published.Revision <= Revision)
        {
            return entries;
        }

        var result = PublishedModelCatalog.Apply(entries, published.Urls, (file, url) => LogUrlMoved(logger, file.FileName, file.Url, url));
        LogPublishedApplied(logger, published.Revision, Revision);
        Revision = published.Revision;
        return result;
    }

    private static string ReadEmbedded()
    {
        using var stream = typeof(ModelCatalog).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidDataException($"The model catalogue resource {ResourceName} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static void Validate(IReadOnlyList<ModelCatalogEntry> entries)
    {
        var modelIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            Require(entry is not null, "an entry is null");
            Require(IsStoreName(entry!.ModelId) && modelIds.Add(entry.ModelId), $"the model ID '{entry.ModelId}' isn't a valid store name, or is repeated");
            var name = entry.ModelId;
            Require(IsStoreName(entry.Version), $"{name}'s version '{entry.Version}' isn't a valid store name");
            Require(!string.IsNullOrWhiteSpace(entry.DisplayName), $"{name} has no display name");
            Require(!string.IsNullOrWhiteSpace(entry.License), $"{name} has no license (D030)");
            Require(IsHttps(entry.LicenseUrl) && IsHttps(entry.Source), $"{name} needs https license and source URLs");
            Require(entry.Tiers is { Count: > 0 }, $"{name} has no tiers");

            var tierIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var tier in entry.Tiers!)
            {
                Require(tier is not null && IsStoreName(tier.TierId) && tierIds.Add(tier.TierId), $"{name} has a tier ID that isn't a valid store name, or is repeated");
                Require(!string.IsNullOrWhiteSpace(tier!.DisplayName), $"{name} tier {tier.TierId} has no display name");
                Require(tier.Files is { Count: > 0 }, $"{name} tier {tier.TierId} has no files");
                Require(!string.IsNullOrWhiteSpace(tier.Precision), $"{name} tier {tier.TierId} has no precision");

                var roles = new HashSet<string>(StringComparer.Ordinal);
                var fileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in tier.Files!)
                {
                    var where = $"{name} tier {tier.TierId}";
                    Require(file is not null, $"{where} has a null file");
                    Require(!string.IsNullOrWhiteSpace(file!.Role) && roles.Add(file.Role), $"{where} has an empty or repeated role");
                    Require(IsPlainFileName(file.FileName) && fileNames.Add(file.FileName), $"{where} has a bad or repeated file name '{file.FileName}'");
                    Require(IsHttps(file.Url), $"{where} file {file.FileName} needs an https URL");
                    Require(file.Size > 0, $"{where} file {file.FileName} needs a size");
                    Require(IsSha256(file.Sha256), $"{where} file {file.FileName} needs a SHA-256 hash (D212)");
                }
            }

            Require(tierIds.Contains(entry.DefaultTier ?? string.Empty), $"{name}'s default tier '{entry.DefaultTier}' isn't one of its tiers");
        }
    }

    /// <summary>
    /// Gets whether a model ID or version is a name the model store accepts: lower-case letters, digits, dots, dashes
    /// and underscores, starting with a letter or digit, at most 100 characters.
    /// </summary>
    private static bool IsStoreName(string? value) =>
        value is { Length: > 0 and <= 100 }
        && (char.IsAsciiLetterLower(value[0]) || char.IsAsciiDigit(value[0]))
        && value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '-' or '_');

    private static bool IsHttps(Uri? uri) => uri is { IsAbsoluteUri: true } && uri.Scheme == Uri.UriSchemeHttps;

    private static bool IsSha256(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit);

    private static bool IsPlainFileName(string? fileName) =>
        !string.IsNullOrWhiteSpace(fileName)
        && fileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && fileName.IndexOfAny(['/', '\\', ':']) < 0
        && fileName is not ("." or "..")
        && !fileName.StartsWith('.');

    private static void Require(bool condition, string problem)
    {
        if (!condition)
        {
            throw new InvalidDataException($"The model catalogue isn't valid: {problem}.");
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The cached model catalogue {Path} can't be read; the embedded one is used")]
    private static partial void LogCacheUnreadable(ILogger logger, Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The cached published model catalogue isn't valid; the embedded one is used")]
    private static partial void LogPublishedInvalid(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Model file {FileName} moves from {OldUrl} to {NewUrl} (published model catalogue)")]
    private static partial void LogUrlMoved(ILogger logger, string fileName, Uri oldUrl, Uri newUrl);

    [LoggerMessage(Level = LogLevel.Information, Message = "Using the published model catalogue's revision {Revision} over the embedded revision {EmbeddedRevision}")]
    private static partial void LogPublishedApplied(ILogger logger, int revision, int embeddedRevision);

    private sealed record CatalogDocument(int Revision, IReadOnlyList<ModelCatalogEntry>? Models);
}
