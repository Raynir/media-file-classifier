using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;

namespace MediaFileClassifier.Ui.Platform;

/// <summary>
/// Asks the user where to save a text file and writes it (E19-S08), so commands can be tested without a window.
/// </summary>
public interface ITextFileSaver
{
    /// <summary>
    /// Shows the save dialog and writes the text to the chosen file.
    /// </summary>
    /// <param name="title">The dialog's title.</param>
    /// <param name="suggestedName">The file name offered.</param>
    /// <param name="fileTypeName">The name of the text file type in the dialog.</param>
    /// <param name="text">The text.</param>
    /// <returns>Where it was saved, or <see langword="null"/> when the user cancelled.</returns>
    /// <exception cref="IOException">The file couldn't be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder can't be written to.</exception>
    Task<SavedTextFile?> SaveAsync(string title, string suggestedName, string fileTypeName, string text);
}

/// <summary>
/// A saved text file.
/// </summary>
/// <param name="FileName">The file's name.</param>
/// <param name="Folder">Its folder on this computer, or <see langword="null"/> when the platform gives none.</param>
public sealed record SavedTextFile(string FileName, string? Folder);

/// <summary>
/// The save dialog of the app's main window, through Avalonia, so it works on every platform head.
/// </summary>
public sealed class AvaloniaTextFileSaver : ITextFileSaver
{
    /// <inheritdoc />
    public async Task<SavedTextFile?> SaveAsync(string title, string suggestedName, string fileTypeName, string text)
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

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = "txt",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(fileTypeName) { Patterns = ["*.txt"] }],
        });
        if (file is null)
        {
            return null;
        }

        using (file)
        {
            await using var stream = await file.OpenWriteAsync();
            if (stream.CanSeek)
            {
                stream.SetLength(0);
            }

            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(text);
            var local = file.TryGetLocalPath();
            return new SavedTextFile(file.Name, local is null ? null : Path.GetDirectoryName(local));
        }
    }
}
