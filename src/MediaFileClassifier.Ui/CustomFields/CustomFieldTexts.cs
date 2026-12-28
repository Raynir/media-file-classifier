using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.CustomFields;

namespace MediaFileClassifier.Ui.CustomFields;

/// <summary>
/// The wording of custom field types and errors.
/// </summary>
public static class CustomFieldTexts
{
    // The labels the app shows for its own fields: a custom field can't take them either.
    private static readonly string[] BuiltInLabelKeys =
    [
        "Details_Title_Label", "Details_Description", "Details_Tags", "Details_Type", "Details_Format", "Details_Dimensions", "Details_FileSize",
        "Details_Status", "Details_DateTaken", "Details_Duration", "Details_FrameRate", "Details_Codecs", "Details_Frames", "Details_Loops",
        "Details_Camera", "Details_Lens", "Details_ColorSpace", "Details_Location", "Details_Folder", "Details_Path", "Details_Imported",
        "Details_Review", "Details_Collections", "Details_Tab_Transcript", "Editor_Field_Summary", "Editor_Field_Notes", "Editor_Field_People",
        "Editor_Field_Objects", "Editor_Field_Scenes", "Editor_Field_Actions", "Editor_Field_Emotions", "Editor_Field_OcrText", "Editor_Field_Transcript",
    ];

    /// <summary>
    /// Gets the name of a type.
    /// </summary>
    /// <param name="localizer">The localizer.</param>
    /// <param name="type">The type.</param>
    /// <returns>The name.</returns>
    public static string Type(Localizer localizer, CustomFieldType type) => localizer.Get($"CustomFields_Type_{type}");

    /// <summary>
    /// Tells whether a name is one the app shows for a field of its own.
    /// </summary>
    /// <param name="localizer">The localizer.</param>
    /// <param name="name">The trimmed name.</param>
    /// <returns>Whether it is.</returns>
    public static bool IsBuiltInLabel(Localizer localizer, string name) =>
        BuiltInLabelKeys.Any(key => CustomField.KeyOf(localizer.Get(key)) == CustomField.KeyOf(name));

    /// <summary>
    /// Words why a change was refused.
    /// </summary>
    /// <param name="localizer">The localizer.</param>
    /// <param name="error">The code.</param>
    /// <param name="name">The name the text is about.</param>
    /// <param name="limit">The limit that was passed.</param>
    /// <returns>The text.</returns>
    public static string Error(Localizer localizer, CustomFieldErrorCode error, string? name = null, int? limit = null) =>
        localizer.Format($"CustomFields_Error_{error}", (object?)limit ?? name ?? string.Empty);
}
