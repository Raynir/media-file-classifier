using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;

namespace MediaFileClassifier.Ui.ViewModels.Tags;

/// <summary>
/// Reads a tag name typed in a dialog by the editor's tag rules (D399).
/// </summary>
internal static class TagNameEntry
{
    /// <summary>
    /// Reads the text. A name that another tag has already gets that tag's spelling.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="text">The typed text.</param>
    /// <param name="tags">Every tag of the library.</param>
    /// <returns>The name, or the error to show.</returns>
    public static (string Name, string? Error) Read(Localizer localizer, string? text, IReadOnlyList<TagUsage> tags)
    {
        var (name, error) = MetadataValidator.CleanTag(text);
        if (error is null)
        {
            return (name, null);
        }

        var message = error.Code switch
        {
            MetadataValidationCode.TagTooLong => localizer.Format("Tags_Error_TooLong", error.Limit ?? 0),
            MetadataValidationCode.TagInvalidCharacter => localizer.Get("Tags_Error_Comma"),
            _ => localizer.Get("Tags_Error_Empty"),
        };
        return (string.Empty, message);
    }

    /// <summary>Gets the library's tag of that name, whatever its case.</summary>
    /// <param name="tags">Every tag of the library.</param>
    /// <param name="name">A clean name.</param>
    /// <returns>The tag, or <see langword="null"/>.</returns>
    public static TagUsage? Find(IReadOnlyList<TagUsage> tags, string name)
    {
        var wanted = TagName.From(name);
        return tags.FirstOrDefault(usage => usage.Tag == wanted);
    }
}
