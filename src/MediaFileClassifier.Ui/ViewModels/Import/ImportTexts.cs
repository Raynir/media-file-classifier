using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.ViewModels.Import;

/// <summary>
/// The texts of a metadata import that depend on a count.
/// </summary>
internal static class ImportTexts
{
    /// <summary>
    /// Formats <paramref name="key"/>, or its "_One" text when the count is one.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="key">The text for any other count.</param>
    /// <param name="count">The count that picks the text.</param>
    /// <param name="args">The text's arguments, or none for the count alone.</param>
    /// <returns>The text.</returns>
    public static string Counted(this Localizer localizer, string key, long count, params object?[] args) =>
        localizer.Format(count == 1 ? key + "_One" : key, args.Length == 0 ? [Format.Number(count)] : args);
}
