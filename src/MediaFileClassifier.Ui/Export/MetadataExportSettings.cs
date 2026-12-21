using MediaFileClassifier.Infrastructure.Abstractions.Settings;

namespace MediaFileClassifier.Ui.Export;

/// <summary>
/// What the export dialog remembers (E07-S08 section 2.1). Not registered, so the settings window doesn't list it.
/// </summary>
public static class MetadataExportSettings
{
    /// <summary>
    /// The format last used: <c>package</c>, <c>csv</c> or <c>json</c>.
    /// </summary>
    public static readonly TextSetting LastFormat = new(
        "export.lastFormat", SettingScope.App, SettingCategories.General, "Setting_ExportLastFormat", defaultValue: "package");
}
