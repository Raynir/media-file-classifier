using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace MediaFileClassifier.Infrastructure.Abstractions.Settings;

/// <summary>
/// A time of day in hours and minutes, stored as <c>22:00</c> (MFC-618).
/// </summary>
/// <param name="key">The setting key.</param>
/// <param name="scope">Where the value is stored.</param>
/// <param name="category">One of <see cref="SettingCategories"/>.</param>
/// <param name="labelKey">Resource key of the label.</param>
/// <param name="defaultValue">The default value.</param>
public sealed class TimeSetting(string key, SettingScope scope, string category, string labelKey, TimeOnly defaultValue)
    : SettingDefinition<TimeOnly>(key, scope, category, labelKey, defaultValue)
{
    private const string Format = "HH:mm";

    private protected override SettingValidationError? ValidateCore(TimeOnly value)
        => value.Ticks % TimeSpan.TicksPerMinute != 0 ? new SettingValidationError("SettingError_WholeMinutes") : null;

    private protected override void Write(Utf8JsonWriter writer, TimeOnly value)
        => writer.WriteStringValue(value.ToString(Format, CultureInfo.InvariantCulture));

    private protected override bool TryRead(JsonElement json, [NotNullWhen(true)] out TimeOnly value)
    {
        value = default;
        return json.ValueKind == JsonValueKind.String
            && TimeOnly.TryParseExact(json.GetString(), Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }
}
