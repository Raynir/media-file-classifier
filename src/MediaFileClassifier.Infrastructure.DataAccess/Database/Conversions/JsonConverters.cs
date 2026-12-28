using System.Text.Json;
using System.Text.Json.Serialization;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;

/// <summary>
/// Stores a <see cref="FieldValue"/> as JSON: a string for a text value, an array for a list value. SQLite's JSON
/// functions can read it, e.g. for full-text indexing.
/// </summary>
internal sealed class FieldValueConverter()
    : ValueConverter<FieldValue, string>(value => ToJson(value), json => FromJson(json))
{
    // A list is an array, a text a string, and a text with its other-language form an object (E06-S04-T09).
    private static string ToJson(FieldValue value) => value switch
    {
        { IsList: true } => JsonSerializer.Serialize(value.Items.ToArray(), DataAccessJsonContext.Default.StringArray),
        { OtherForm: { } form } => JsonSerializer.Serialize(new FieldTextJson(value.Items[0], form), DataAccessJsonContext.Default.FieldTextJson),
        _ => JsonSerializer.Serialize(value.Items[0], DataAccessJsonContext.Default.String),
    };

    private static FieldValue FromJson(string json)
    {
        if (json.StartsWith('['))
        {
            return FieldValue.FromList(JsonSerializer.Deserialize(json, DataAccessJsonContext.Default.StringArray) ?? []);
        }

        if (json.StartsWith('{'))
        {
            var text = JsonSerializer.Deserialize(json, DataAccessJsonContext.Default.FieldTextJson);
            return FieldValue.FromText(text?.Text ?? string.Empty).WithOtherForm(text?.Other);
        }

        return FieldValue.FromText(JsonSerializer.Deserialize(json, DataAccessJsonContext.Default.String) ?? string.Empty);
    }
}

/// <summary>
/// Stores <see cref="FolderRules"/> as a JSON object.
/// </summary>
internal sealed class FolderRulesConverter()
    : ValueConverter<FolderRules, string>(rules => ToJson(rules), json => FromJson(json))
{
    private static string ToJson(FolderRules rules) => JsonSerializer.Serialize(
        new FolderRulesJson(rules.IncludeSubfolders, [.. rules.IncludePatterns], [.. rules.ExcludePatterns], rules.IncludeHidden, rules.IncludeCloudPlaceholders),
        DataAccessJsonContext.Default.FolderRulesJson);

    private static FolderRules FromJson(string json)
    {
        var stored = JsonSerializer.Deserialize(json, DataAccessJsonContext.Default.FolderRulesJson)
            ?? throw new JsonException("Folder rules are missing.");
        return new FolderRules
        {
            IncludeSubfolders = stored.IncludeSubfolders,
            IncludePatterns = stored.IncludePatterns,
            ExcludePatterns = stored.ExcludePatterns,
            IncludeHidden = stored.IncludeHidden,
            IncludeCloudPlaceholders = stored.IncludeCloudPlaceholders,
        };
    }
}

/// <summary>
/// Stores <see cref="LibrarySettings"/> as a JSON object.
/// </summary>
internal sealed class LibrarySettingsConverter()
    : ValueConverter<LibrarySettings, string>(settings => ToJson(settings), json => FromJson(json))
{
    private static string ToJson(LibrarySettings settings) => JsonSerializer.Serialize(
        new LibrarySettingsJson(
            settings.AnalyzeAutomatically,
            settings.ActiveSearchModelId?.Value,
            settings.RetainedPreviousRuns,
            settings.ThumbnailTileSize,
            ToJson(settings.AnalysisProfile),
            settings.EmbeddingSwitchThreshold,
            settings.LastFilters.Length > 0 ? settings.LastFilters : null,
            settings.ProcessingPaused ? true : null,
            settings.PausedPools.Count > 0 ? [.. settings.PausedPools.Select(pool => pool.ToString())] : null,
            settings.QuickSyncOnOpen ? null : false,
            settings.MonitoringEnabled ? null : false,
            settings.VisualDuplicateSensitivity == VisualDuplicateSensitivity.Strict ? null : settings.VisualDuplicateSensitivity.ToString(),
            settings.ConfidenceThreshold == LibrarySettings.DefaultConfidenceThreshold ? null : settings.ConfidenceThreshold,
            settings.ReviewPageSize == LibrarySettings.DefaultReviewPageSize ? null : settings.ReviewPageSize,
            settings.ReviewTileSize == LibrarySettings.DefaultReviewTileSize ? null : settings.ReviewTileSize,
            settings.CollectionsExpanded.Length > 0 ? settings.CollectionsExpanded : null,
            settings.HistoryRetention == HistoryRetention.OneYear ? null : settings.HistoryRetention.ToString(),
            settings.SidecarsEnabled ? true : null,
            settings.SidecarFolders.Count > 0
                ? [.. settings.SidecarFolders.Select(folder => new SidecarFolderJson(folder.FolderId.Value, folder.Mode.ToString(), folder.Position, folder.WritesAll, folder.HasSkipped, folder.Since))]
                : null,
            settings.TagsSort.Length > 0 ? settings.TagsSort : null,
            settings.ReadsSidecars ? null : false,
            settings.SearchFieldSort.Length > 0 ? settings.SearchFieldSort : null,
            settings.BrowseFieldSort.Length > 0 ? settings.BrowseFieldSort : null),
        DataAccessJsonContext.Default.LibrarySettingsJson);

    private static LibrarySettings FromJson(string json)
    {
        var stored = JsonSerializer.Deserialize(json, DataAccessJsonContext.Default.LibrarySettingsJson)
            ?? throw new JsonException("Library settings are missing.");
        return new LibrarySettings
        {
            AnalyzeAutomatically = stored.AnalyzeAutomatically,
            ActiveSearchModelId = stored.ActiveSearchModelId is { } id ? new Id<ModelRegistration>(id) : null,
            RetainedPreviousRuns = stored.RetainedPreviousRuns,
            ThumbnailTileSize = stored.ThumbnailTileSize is > 0 and var size ? size : LibrarySettings.DefaultThumbnailTileSize,
            AnalysisProfile = stored.AnalysisProfile is { } profile ? FromJson(profile) : AnalysisProfile.Default,
            EmbeddingSwitchThreshold = stored.EmbeddingSwitchThreshold is > 0 and <= 1 and var threshold
                ? threshold
                : LibrarySettings.DefaultEmbeddingSwitchThreshold,
            LastFilters = stored.LastFilters ?? string.Empty,
            CollectionsExpanded = stored.CollectionsExpanded ?? string.Empty,
            SearchFieldSort = stored.SearchFieldSort ?? string.Empty,
            BrowseFieldSort = stored.BrowseFieldSort ?? string.Empty,
            TagsSort = stored.TagsSort ?? string.Empty,

            // An unknown period of a newer version keeps everything rather than deleting too much.
            HistoryRetention = stored.HistoryRetention is not { } retention ? HistoryRetention.OneYear
                : Enum.TryParse<HistoryRetention>(retention, out var known) && Enum.IsDefined(known) ? known
                : HistoryRetention.Forever,
            ProcessingPaused = stored.ProcessingPaused ?? false,
            SidecarsEnabled = stored.SidecarsEnabled ?? false,
            ReadsSidecars = stored.ReadsSidecars ?? true,

            // A mode this version doesn't know writes nothing: the safe choice for files next to the user's media.
            SidecarFolders = [.. (stored.SidecarFolders ?? []).Select(folder => new SidecarFolder(
                new Id<IndexedFolder>(folder.FolderId),
                Enum.TryParse<SidecarMode>(folder.Mode, out var mode) && Enum.IsDefined(mode) ? mode : SidecarMode.Off)
            {
                Position = folder.Position,
                WritesAll = folder.WritesAll,
                HasSkipped = folder.HasSkipped,
                Since = folder.Since,
            })],
            QuickSyncOnOpen = stored.QuickSyncOnOpen ?? true,
            MonitoringEnabled = stored.MonitoringEnabled ?? true,
            ConfidenceThreshold = stored.ConfidenceThreshold is >= 0 and <= 1 and var confidence ? confidence : LibrarySettings.DefaultConfidenceThreshold,
            ReviewPageSize = stored.ReviewPageSize is > 0 and var pageSize ? pageSize : LibrarySettings.DefaultReviewPageSize,
            ReviewTileSize = stored.ReviewTileSize is > 0 and var reviewTile ? reviewTile : LibrarySettings.DefaultReviewTileSize,

            // A sensitivity this version doesn't know reads as the default.
            VisualDuplicateSensitivity = Enum.TryParse<VisualDuplicateSensitivity>(stored.VisualDuplicateSensitivity, out var sensitivity)
                && Enum.IsDefined(sensitivity)
                ? sensitivity
                : VisualDuplicateSensitivity.Strict,

            // A pool name this version doesn't know is dropped, so the library still opens.
            PausedPools = stored.PausedPools is { } pools
                ? [.. pools.Select(name => Enum.TryParse<ResourcePool>(name, out var pool) ? (ResourcePool?)pool : null).OfType<ResourcePool>().Distinct()]
                : [],
        };
    }

    private static AnalysisProfileJson ToJson(AnalysisProfile profile) =>
        new([.. profile.Analyzers.Select(settings => new AnalyzerSettingsJson(
            settings.Analyzer,
            settings.Enabled,
            settings.ProviderId,
            settings.ModelId,
            settings.MaxTags,
            settings.Language,
            settings.PromptVersion,
            settings.PreFilterWithDetector))]);

    // An analyzer added in a later version (the transcript, E06-S09) joins a stored profile with its default settings,
    // so an existing library gets it as a new one does (D895).
    private static AnalysisProfile FromJson(AnalysisProfileJson profile)
    {
        var stored = profile.Analyzers.Select(settings => new AnalyzerSettings(settings.Analyzer)
        {
            Enabled = settings.Enabled,
            ProviderId = settings.ProviderId,
            ModelId = settings.ModelId,
            MaxTags = settings.MaxTags,
            Language = settings.Language,
            PromptVersion = settings.PromptVersion,
            PreFilterWithDetector = settings.PreFilterWithDetector,
        }).ToList();
        var added = AnalysisProfile.Default.Analyzers
            .Where(settings => !stored.Exists(known => string.Equals(known.Analyzer, settings.Analyzer, StringComparison.Ordinal)));
        return new([.. stored, .. added]);
    }
}

/// <summary>
/// Stores a list of item IDs, e.g. a job's targets, as a JSON array.
/// </summary>
internal sealed class ItemIdListConverter()
    : ValueConverter<IReadOnlyList<Id<MediaItem>>, string>(ids => ToJson(ids), json => FromJson(json))
{
    private static string ToJson(IReadOnlyList<Id<MediaItem>> ids) =>
        JsonSerializer.Serialize(ids.Select(id => id.Value).ToArray(), DataAccessJsonContext.Default.GuidArray);

    private static IReadOnlyList<Id<MediaItem>> FromJson(string json) =>
        [.. (JsonSerializer.Deserialize(json, DataAccessJsonContext.Default.GuidArray) ?? []).Select(id => new Id<MediaItem>(id))];
}

/// <summary>
/// Compares lists of item IDs by content, so EF Core notices a replaced list with the same IDs as unchanged.
/// </summary>
internal sealed class ItemIdListComparer()
    : ValueComparer<IReadOnlyList<Id<MediaItem>>>(
        (left, right) => left == null ? right == null : right != null && left.SequenceEqual(right),
        ids => ids.Aggregate(0, (hash, id) => HashCode.Combine(hash, id)),
        ids => ids.ToArray());

/// <summary>
/// Stores a list of extraction warnings as a JSON array of codes and details.
/// </summary>
internal sealed class ExtractionWarningListConverter()
    : ValueConverter<IReadOnlyList<ExtractionWarning>, string>(warnings => ToJson(warnings), json => FromJson(json))
{
    private static string ToJson(IReadOnlyList<ExtractionWarning> warnings) => JsonSerializer.Serialize(
        warnings.Select(warning => new ExtractionWarningJson(warning.Code, warning.Detail)).ToArray(),
        DataAccessJsonContext.Default.ExtractionWarningJsonArray);

    private static IReadOnlyList<ExtractionWarning> FromJson(string json) =>
        [.. (JsonSerializer.Deserialize(json, DataAccessJsonContext.Default.ExtractionWarningJsonArray) ?? [])
            .Select(warning => new ExtractionWarning(warning.Code, warning.Detail))];
}

/// <summary>
/// Compares lists of extraction warnings by content.
/// </summary>
internal sealed class ExtractionWarningListComparer()
    : ValueComparer<IReadOnlyList<ExtractionWarning>>(
        (left, right) => left == null ? right == null : right != null && left.SequenceEqual(right),
        warnings => warnings.Aggregate(0, (hash, warning) => HashCode.Combine(hash, warning)),
        warnings => warnings.ToArray());

/// <summary>
/// Stored shape of <see cref="ExtractionWarning"/>.
/// </summary>
internal sealed record ExtractionWarningJson(string Code, string? Detail);

/// <summary>
/// Stored shape of <see cref="FolderRules"/>. Fields added later are optional, so folders stored before them read
/// as the defaults.
/// </summary>
internal sealed record FolderRulesJson(bool IncludeSubfolders, string[] IncludePatterns, string[] ExcludePatterns,
    bool IncludeHidden = false,
    bool IncludeCloudPlaceholders = false);

/// <summary>
/// Stored shape of <see cref="LibrarySettings"/>. Fields added later are optional, so libraries stored before them read
/// as the defaults.
/// </summary>
internal sealed record LibrarySettingsJson(
    bool AnalyzeAutomatically,
    Guid? ActiveSearchModelId,
    int RetainedPreviousRuns,
    int? ThumbnailTileSize = null,
    AnalysisProfileJson? AnalysisProfile = null,
    double? EmbeddingSwitchThreshold = null,
    string? LastFilters = null,
    bool? ProcessingPaused = null,
    string[]? PausedPools = null,
    bool? QuickSyncOnOpen = null,
    bool? MonitoringEnabled = null,
    string? VisualDuplicateSensitivity = null,
    double? ConfidenceThreshold = null,
    int? ReviewPageSize = null,
    int? ReviewTileSize = null,
    string? CollectionsExpanded = null,
    string? HistoryRetention = null,
    bool? SidecarsEnabled = null,
    SidecarFolderJson[]? SidecarFolders = null,
    string? TagsSort = null,
    bool? ReadsSidecars = null,
    string? SearchFieldSort = null,
    string? BrowseFieldSort = null);

/// <summary>
/// Stored shape of <see cref="SidecarFolder"/>.
/// </summary>
internal sealed record SidecarFolderJson(Guid FolderId, string Mode, long? Position = null, bool WritesAll = false, bool HasSkipped = false, long? Since = null);

/// <summary>
/// Stored shape of <see cref="AnalysisProfile"/>. Libraries stored before it read as <see cref="AnalysisProfile.Default"/>.
/// </summary>
internal sealed record AnalysisProfileJson(AnalyzerSettingsJson[] Analyzers);

/// <summary>
/// Stored shape of <see cref="AnalyzerSettings"/>.
/// </summary>
internal sealed record AnalyzerSettingsJson(
    string Analyzer,
    bool Enabled,
    string? ProviderId,
    string? ModelId,
    int? MaxTags,
    string? Language,
    string? PromptVersion,
    bool PreFilterWithDetector = false);

/// <summary>
/// Stored shape of a text <see cref="FieldValue"/> with its other-language form.
/// </summary>
internal sealed record FieldTextJson(string Text, string? Other);

/// <summary>
/// Source-generated JSON serialization, which needs no reflection and so trims safely on Android (D004).
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(Guid[]))]
[JsonSerializable(typeof(ExtractionWarningJson[]))]
[JsonSerializable(typeof(FolderRulesJson))]
[JsonSerializable(typeof(LibrarySettingsJson))]
[JsonSerializable(typeof(FieldTextJson))]
[JsonSerializable(typeof(Dictionary<string, long>))]
[JsonSerializable(typeof(PackageImportSummary))]
internal sealed partial class DataAccessJsonContext : JsonSerializerContext;

/// <summary>
/// Stores the counts of an activity event as a JSON object of numbers.
/// </summary>
internal sealed class ActivityCountsConverter()
    : ValueConverter<IReadOnlyDictionary<string, long>, string>(counts => ToJson(counts), json => FromJson(json))
{
    private static string ToJson(IReadOnlyDictionary<string, long> counts) =>
        JsonSerializer.Serialize(counts.ToDictionary(pair => pair.Key, pair => pair.Value), DataAccessJsonContext.Default.DictionaryStringInt64);

    private static IReadOnlyDictionary<string, long> FromJson(string json) =>
        JsonSerializer.Deserialize(json, DataAccessJsonContext.Default.DictionaryStringInt64) ?? [];
}

/// <summary>
/// Compares the counts of activity events by content.
/// </summary>
internal sealed class ActivityCountsComparer()
    : ValueComparer<IReadOnlyDictionary<string, long>>(
        (left, right) => left == null ? right == null : right != null && left.Count == right.Count && left.All(pair => right.ContainsKey(pair.Key) && right[pair.Key] == pair.Value),
        counts => counts.Aggregate(0, (hash, pair) => hash ^ HashCode.Combine(pair.Key, pair.Value)),
        counts => counts.ToDictionary(pair => pair.Key, pair => pair.Value));
