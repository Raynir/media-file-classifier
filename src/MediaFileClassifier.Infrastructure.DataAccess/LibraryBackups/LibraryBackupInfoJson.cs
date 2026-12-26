using System.Text.Json;
using System.Text.Json.Serialization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryBackups;

/// <summary>
/// The info part as JSON. Every value can be missing, so a newer or changed file is recognised instead of failing.
/// </summary>
internal sealed record LibraryBackupInfoJson
{
    public string? Format { get; init; }

    public int? FormatVersion { get; init; }

    public Guid? LibraryId { get; init; }

    public string? LibraryName { get; init; }

    public DateTimeOffset? CreatedAt { get; init; }

    public string? AppVersion { get; init; }

    public int? SchemaVersion { get; init; }

    public int? ItemCount { get; init; }

    public long? DatabaseBytes { get; init; }

    public bool? Automatic { get; init; }

    public bool? Thumbnails { get; init; }

    /// <summary>
    /// Writes an info part.
    /// </summary>
    /// <param name="info">The info.</param>
    /// <returns>UTF-8 JSON.</returns>
    public static byte[] Serialize(LibraryBackupInfo info) =>
        JsonSerializer.SerializeToUtf8Bytes(
            new LibraryBackupInfoJson
            {
                Format = LibraryBackupFormat.Name,
                FormatVersion = info.FormatVersion,
                LibraryId = info.LibraryId.Value,
                LibraryName = info.LibraryName,
                CreatedAt = info.CreatedAt,
                AppVersion = info.AppVersion,
                SchemaVersion = info.SchemaVersion,
                ItemCount = info.ItemCount,
                DatabaseBytes = info.DatabaseBytes,
                Automatic = info.IsAutomatic,
                Thumbnails = info.HasThumbnails,
            },
            LibraryBackupJsonContext.Default.LibraryBackupInfoJson);

    /// <summary>
    /// Reads an info part.
    /// </summary>
    /// <param name="json">UTF-8 JSON.</param>
    /// <returns>What the file is, and its info when every value is there.</returns>
    public static LibraryBackupReading Parse(ReadOnlySpan<byte> json)
    {
        LibraryBackupInfoJson? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(json, LibraryBackupJsonContext.Default.LibraryBackupInfoJson);
        }
        catch (JsonException exception)
        {
            return new LibraryBackupReading(LibraryBackupState.Damaged, Problem: "The info part isn't valid: " + exception.Message);
        }

        if (parsed?.Format != LibraryBackupFormat.Name)
        {
            return new LibraryBackupReading(LibraryBackupState.NotABackup, Problem: "The info part is of another kind of file.");
        }

        var info = parsed.ToInfo();
        if (parsed.FormatVersion > LibraryBackupFormat.Version || parsed.SchemaVersion > Library.CurrentSchemaVersion)
        {
            return new LibraryBackupReading(
                LibraryBackupState.NewerVersion,
                info,
                $"Format version {parsed.FormatVersion}, schema version {parsed.SchemaVersion}.");
        }

        return info is null
            ? new LibraryBackupReading(LibraryBackupState.Damaged, Problem: "The info part misses a value.")
            : new LibraryBackupReading(LibraryBackupState.Ok, info);
    }

    private LibraryBackupInfo? ToInfo() =>
        FormatVersion is { } format and > 0
        && LibraryId is { } id && id != Guid.Empty
        && !string.IsNullOrWhiteSpace(LibraryName)
        && CreatedAt is { } createdAt
        && SchemaVersion is { } schema and > 0
        && ItemCount is { } items and >= 0
        && DatabaseBytes is { } bytes and >= 0
            ? new LibraryBackupInfo(
                format,
                new Id<Library>(id),
                LibraryName,
                createdAt,
                AppVersion ?? string.Empty,
                schema,
                items,
                bytes,
                Automatic ?? false,
                Thumbnails ?? false)
            : null;
}

/// <summary>
/// Source-generated serialization of the info part.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(LibraryBackupInfoJson))]
internal sealed partial class LibraryBackupJsonContext : JsonSerializerContext;
