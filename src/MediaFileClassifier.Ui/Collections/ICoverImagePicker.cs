using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using MediaFileClassifier.Infrastructure.Abstractions.Formats;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Collections;

/// <summary>
/// Asks the user for an image file to use as a collection's cover (E11-S03-T03), so the cover commands can be tested
/// without a window.
/// </summary>
public interface ICoverImagePicker
{
    /// <summary>
    /// Shows the file picker for one image.
    /// </summary>
    /// <returns>The path of the picked file, or <see langword="null"/> when the user cancelled.</returns>
    Task<string?> PickAsync();
}

/// <summary>
/// The picker of the app's main window, through Avalonia. It offers the image formats the app knows (D010); the file is
/// only read, never added to the library.
/// </summary>
/// <param name="formats">The supported formats (the registry's handlers).</param>
/// <param name="localizer">UI strings.</param>
public sealed class AvaloniaCoverImagePicker(IEnumerable<IMediaFormatHandler> formats, Localizer localizer) : ICoverImagePicker
{
    /// <inheritdoc />
    public async Task<string?> PickAsync()
    {
        var topLevel = Application.Current?.ApplicationLifetime switch
        {
            IClassicDesktopStyleApplicationLifetime desktop => desktop.MainWindow,
            ISingleViewApplicationLifetime singleView => TopLevel.GetTopLevel(singleView.MainView),
            _ => null,
        };
        if (topLevel is null)
        {
            return null;
        }

        var patterns = formats
            .Where(handler => handler.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            .SelectMany(handler => handler.Extensions)
            .Select(extension => "*" + extension)
            .ToList();
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = localizer.Get("Cover_PickTitle"),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(localizer.Get("Cover_PickFileType")) { Patterns = patterns }],
        });
        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }
}
