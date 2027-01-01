using System.Text.Json.Serialization;
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;

namespace MediaFileClassifier.Infrastructure.Notifications;

/// <summary>
/// The content of a history file.
/// </summary>
/// <param name="Version">The format's version.</param>
/// <param name="Entries">The entries, newest first.</param>
internal sealed record NotificationHistoryDocument(int Version, IReadOnlyList<StoredNotification> Entries);

/// <summary>
/// Reads only a history file's version, whatever else a newer app wrote in it.
/// </summary>
/// <param name="Version">The format's version.</param>
internal sealed record NotificationHistoryHeader(int Version);

/// <summary>
/// Source-generated JSON of the history files. A missing or null value makes a file damaged instead of an entry half empty.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(NotificationHistoryDocument))]
[JsonSerializable(typeof(NotificationHistoryHeader))]
internal sealed partial class NotificationHistoryJson : JsonSerializerContext
{
}
