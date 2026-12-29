using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

/// <summary>
/// The package's own encodings (D074, <c>docs/library-package-format.md</c> "Encoding"), independent of the library
/// schema. The reader (E07-S09) decodes with the same rules.
/// </summary>
internal static class PackageEncoding
{
    /// <summary>
    /// An ID as a 16-byte BLOB in RFC 9562 byte order.
    /// </summary>
    /// <typeparam name="T">The entity.</typeparam>
    /// <param name="id">The ID.</param>
    /// <returns>The bytes.</returns>
    public static byte[] Id<T>(Id<T> id) => Guid(id.Value);

    /// <summary>
    /// An optional ID as a 16-byte BLOB, or <see langword="null"/>.
    /// </summary>
    /// <typeparam name="T">The entity.</typeparam>
    /// <param name="id">The ID.</param>
    /// <returns>The bytes, or <see langword="null"/>.</returns>
    public static byte[]? Id<T>(Id<T>? id) => id is { } value ? Id(value) : null;

    /// <summary>
    /// A UUID as a 16-byte BLOB in RFC 9562 byte order.
    /// </summary>
    /// <param name="value">The UUID.</param>
    /// <returns>The bytes.</returns>
    public static byte[] Guid(Guid value) => value.ToByteArray(bigEndian: true);

    /// <summary>
    /// Reads a UUID written by <see cref="Guid(System.Guid)"/>.
    /// </summary>
    /// <param name="bytes">The 16 bytes.</param>
    /// <returns>The UUID.</returns>
    /// <exception cref="InvalidDataException">The value isn't 16 bytes.</exception>
    public static Guid ReadGuid(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        return bytes.Length == 16 ? new(bytes, bigEndian: true) : throw new InvalidDataException($"An ID has {bytes.Length} bytes, not 16.");
    }

    /// <summary>
    /// Reads a timestamp written by <see cref="Time(DateTimeOffset)"/>.
    /// </summary>
    /// <param name="text">The ISO 8601 text with its offset.</param>
    /// <returns>The time.</returns>
    /// <exception cref="InvalidDataException">The text isn't such a time.</exception>
    public static DateTimeOffset ReadTime(string text) =>
        DateTimeOffset.TryParseExact(text, "o", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time
            : throw new InvalidDataException($"'{text}' isn't an ISO 8601 time with an offset.");

    /// <summary>
    /// Reads a fingerprint or content hash written by <see cref="Hash(UInt128?)"/>.
    /// </summary>
    /// <param name="bytes">The 16 bytes, or <see langword="null"/>.</param>
    /// <returns>The hash, or <see langword="null"/>.</returns>
    /// <exception cref="InvalidDataException">The value isn't 16 bytes.</exception>
    public static UInt128? ReadHash128(byte[]? bytes) => bytes switch
    {
        null => null,
        { Length: 16 } => BinaryPrimitives.ReadUInt128BigEndian(bytes),
        _ => throw new InvalidDataException($"A hash has {bytes.Length} bytes, not 16."),
    };

    /// <summary>
    /// Reads a perceptual hash written by <see cref="Hash(ulong?)"/>.
    /// </summary>
    /// <param name="bytes">The 8 bytes, or <see langword="null"/>.</param>
    /// <returns>The hash, or <see langword="null"/>.</returns>
    /// <exception cref="InvalidDataException">The value isn't 8 bytes.</exception>
    public static ulong? ReadHash64(byte[]? bytes) => bytes switch
    {
        null => null,
        { Length: 8 } => BinaryPrimitives.ReadUInt64BigEndian(bytes),
        _ => throw new InvalidDataException($"A perceptual hash has {bytes.Length} bytes, not 8."),
    };

    /// <summary>
    /// Reads an enum written by <see cref="Name{T}(T?)"/>: its exact member name. A number, or a name this app doesn't
    /// know (a newer minor format, D075), gives <see langword="null"/>, so the caller skips the row and counts it.
    /// </summary>
    /// <typeparam name="T">The enum.</typeparam>
    /// <param name="text">The name.</param>
    /// <returns>The value, or <see langword="null"/> when it isn't a known member name.</returns>
    public static T? ReadName<T>(string? text)
        where T : struct, Enum
    {
        // Enum.TryParse also takes numbers, padding and comma lists, which the format never writes: only an exact
        // member name counts.
        return Enum.TryParse<T>(text, ignoreCase: false, out var value) && Enum.IsDefined(value)
            && string.Equals(value.ToString(), text, StringComparison.Ordinal) ? value : null;
    }

    /// <summary>
    /// A timestamp as ISO 8601 round-trip text with its offset.
    /// </summary>
    /// <param name="value">The time.</param>
    /// <returns>The text.</returns>
    public static string Time(DateTimeOffset value) => value.ToString("o", CultureInfo.InvariantCulture);

    /// <summary>
    /// An optional timestamp, or <see langword="null"/>.
    /// </summary>
    /// <param name="value">The time.</param>
    /// <returns>The text, or <see langword="null"/>.</returns>
    public static string? Time(DateTimeOffset? value) => value is { } time ? Time(time) : null;

    /// <summary>
    /// A wall-clock time, such as <c>DateTaken</c>, as ISO 8601 without an offset.
    /// </summary>
    /// <param name="value">The time.</param>
    /// <returns>The text, or <see langword="null"/>.</returns>
    public static string? WallClock(DateTime? value) =>
        value is { } time ? DateTime.SpecifyKind(time, DateTimeKind.Unspecified).ToString("o", CultureInfo.InvariantCulture) : null;

    /// <summary>
    /// Reads a wall-clock time.
    /// </summary>
    /// <param name="text">The text written by <see cref="WallClock"/>.</param>
    /// <returns>The time, without a time zone.</returns>
    /// <exception cref="InvalidDataException">The text isn't an ISO 8601 time.</exception>
    public static DateTime ReadWallClock(string text) =>
        DateTime.TryParseExact(text, "o", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? DateTime.SpecifyKind(time, DateTimeKind.Unspecified)
            : throw new InvalidDataException($"'{text}' isn't an ISO 8601 time.");

    /// <summary>
    /// A duration in whole milliseconds.
    /// </summary>
    /// <param name="value">The duration.</param>
    /// <returns>The milliseconds, or <see langword="null"/>.</returns>
    public static long? Milliseconds(TimeSpan? value) => value is { } span ? span.Ticks / TimeSpan.TicksPerMillisecond : null;

    /// <summary>
    /// A fingerprint or content hash as a 16-byte big-endian BLOB.
    /// </summary>
    /// <param name="value">The hash.</param>
    /// <returns>The bytes, or <see langword="null"/>.</returns>
    public static byte[]? Hash(UInt128? value)
    {
        if (value is not { } hash)
        {
            return null;
        }

        var bytes = new byte[16];
        BinaryPrimitives.WriteUInt128BigEndian(bytes, hash);
        return bytes;
    }

    /// <summary>
    /// A perceptual hash as an 8-byte big-endian BLOB.
    /// </summary>
    /// <param name="value">The hash.</param>
    /// <returns>The bytes, or <see langword="null"/>.</returns>
    public static byte[]? Hash(ulong? value)
    {
        if (value is not { } hash)
        {
            return null;
        }

        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, hash);
        return bytes;
    }

    /// <summary>
    /// An enum as its member name, never its number.
    /// </summary>
    /// <typeparam name="T">The enum.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>The name, or <see langword="null"/>.</returns>
    public static string? Name<T>(T? value)
        where T : struct, Enum => value?.ToString();

    /// <summary>
    /// An enum as its member name, never its number.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The name.</returns>
    public static string Name(Enum value) => value.ToString();

    /// <summary>
    /// A boolean as 0 or 1.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>0 or 1, or <see langword="null"/>.</returns>
    public static long? Flag(bool? value) => value is { } flag ? (flag ? 1 : 0) : null;

    /// <summary>
    /// A field value: the text of a text value, a JSON array of strings for a list.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The text.</returns>
    public static string Value(FieldValue value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return value.IsList ? List(value.Items) : value.Items[0];
    }

    /// <summary>
    /// A custom field value: the text, a number with a dot, a date as 2026-12-24 or the stars. A choice is stored by its ID
    /// in its own column.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The text, or <see langword="null"/> for a choice.</returns>
    public static string? CustomValue(CustomFieldValue value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return value.Type == CustomFieldType.Choice ? null : CustomFieldFormat.ToInvariantText(value);
    }

    /// <summary>
    /// Reads <see cref="CustomValue"/> back.
    /// </summary>
    /// <param name="type">The field's type.</param>
    /// <param name="text">The stored text.</param>
    /// <param name="choice">The choice, for a Choice field.</param>
    /// <returns>The value, or <see langword="null"/> when it isn't one of the type.</returns>
    public static CustomFieldValue? ReadCustomValue(CustomFieldType type, string? text, Id<CustomFieldChoice>? choice) => type switch
    {
        CustomFieldType.Text when !string.IsNullOrWhiteSpace(text) && text.Length <= CustomFieldLimits.TextLength => CustomFieldValue.FromText(text),
        CustomFieldType.Number when CustomFieldFormat.TryReadNumber(text, CultureInfo.InvariantCulture, out var number) => number,
        CustomFieldType.Date when CustomFieldFormat.TryReadDate(text, CultureInfo.InvariantCulture, out var date) => date,
        CustomFieldType.Choice when choice is { } id => CustomFieldValue.FromChoice(id),
        CustomFieldType.Rating when int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var stars) =>
            CustomFieldValue.FromStored(type, null, stars, null, null),
        _ => null,
    };

    /// <summary>
    /// A list of strings as a JSON array.
    /// </summary>
    /// <param name="items">The strings.</param>
    /// <returns>The JSON.</returns>
    public static string List(IReadOnlyList<string> items) => JsonSerializer.Serialize(items.ToArray(), DataAccessJsonContext.Default.StringArray);

    /// <summary>
    /// A <see cref="RunReference"/> snapshot as a JSON object.
    /// </summary>
    /// <param name="run">The snapshot.</param>
    /// <returns>The JSON, or <see langword="null"/>.</returns>
    public static string? Run(RunReference? run)
    {
        if (run is null)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("run_id", run.RunId.Value);
            json.WriteString("analyzer", run.Analyzer);
            json.WriteString("model_id", run.ModelId.Value);
            if (run.PromptVersion is null)
            {
                json.WriteNull("prompt_version");
            }
            else
            {
                json.WriteString("prompt_version", run.PromptVersion);
            }

            json.WriteString("run_at", Time(run.RunAt));
            json.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// Extraction warnings as a JSON array of <c>{"code", "detail"}</c> objects, details scrubbed of paths.
    /// </summary>
    /// <param name="warnings">The warnings.</param>
    /// <returns>The JSON.</returns>
    public static string Warnings(IReadOnlyList<ExtractionWarning> warnings)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartArray();
            foreach (var warning in warnings)
            {
                json.WriteStartObject();
                json.WriteString("code", warning.Code);
                var detail = RawMetadataScrubber.ContainsAbsolutePath(warning.Detail) ? null : warning.Detail;
                if (detail is null)
                {
                    json.WriteNull("detail");
                }
                else
                {
                    json.WriteString("detail", detail);
                }

                json.WriteEndObject();
            }

            json.WriteEndArray();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// A list of IDs as a JSON array of UUID strings.
    /// </summary>
    /// <typeparam name="T">The entity.</typeparam>
    /// <param name="ids">The IDs.</param>
    /// <returns>The JSON.</returns>
    public static string IdList<T>(IEnumerable<Id<T>> ids) =>
        JsonSerializer.Serialize(ids.Select(id => id.Value.ToString()).ToArray(), DataAccessJsonContext.Default.StringArray);
}
