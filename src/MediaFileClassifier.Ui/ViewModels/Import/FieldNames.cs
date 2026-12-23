using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Import;

/// <summary>
/// The names of the descriptive fields, as the details panel has them.
/// </summary>
internal static class FieldNames
{
    public static string Of(Localizer localizer, DescriptiveField field) => localizer.Get(field switch
    {
        DescriptiveField.Title => "Details_Title_Label",
        DescriptiveField.Description => "Details_Description",
        _ => "Editor_Field_" + field,
    });
}
