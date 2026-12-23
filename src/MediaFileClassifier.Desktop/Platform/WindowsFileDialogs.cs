using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;

namespace MediaFileClassifier.Desktop.Platform;

/// <summary>
/// Windows Save and Open file dialogs (MFC-1186): Avalonia's storage provider of the main window.
/// </summary>
internal sealed class WindowsFileDialogs : IFileDialogs
{
#if DEBUG
    /// <summary>
    /// Gets or sets the path the UI smoke tool's <c>save-as</c> step answers the Save dialog with, since a script can't
    /// drive the system dialog; <see langword="null"/> shows the real dialog.
    /// </summary>
    internal static string? SmokeSavePath { get; set; }

    /// <summary>
    /// Gets or sets the path the UI smoke tool's <c>open-file</c> step answers the Open dialog with.
    /// </summary>
    internal static string? SmokeOpenPath { get; set; }
#endif

    /// <inheritdoc />
    public async Task<string?> PickSaveFileAsync(SaveFileRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
#if DEBUG
        if (SmokeSavePath is { } smoke)
        {
            return smoke;
        }
#endif

        var options = new FilePickerSaveOptions
        {
            Title = request.Title,
            SuggestedFileName = request.SuggestedName,
            FileTypeChoices = ToPickerTypes(request.FileTypes),
            DefaultExtension = GetDefaultExtension(request.FileTypes),
            ShowOverwritePrompt = true,
        };
        var file = await Dispatcher.UIThread.InvokeAsync(() => GetStorageProvider().SaveFilePickerAsync(options));
        return file is null ? null : file.TryGetLocalPath() ?? throw new InvalidOperationException("The chosen file has no local path.");
    }

    /// <inheritdoc />
    public async Task<string?> PickOpenFileAsync(OpenFileRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
#if DEBUG
        if (SmokeOpenPath is { } smoke)
        {
            return smoke;
        }
#endif

        var options = new FilePickerOpenOptions
        {
            Title = request.Title,
            AllowMultiple = false,
            FileTypeFilter = ToPickerTypes(request.FileTypes),
        };
        var files = await Dispatcher.UIThread.InvokeAsync(() => GetStorageProvider().OpenFilePickerAsync(options));
        return files.Count == 0 ? null : files[0].TryGetLocalPath() ?? throw new InvalidOperationException("The chosen file has no local path.");
    }

    /// <summary>
    /// Converts file types to the picker's. No types means all files, which the picker shows when given none.
    /// </summary>
    /// <param name="types">The types to offer.</param>
    /// <returns>The picker's types, or <see langword="null"/> for all files.</returns>
    internal static IReadOnlyList<FilePickerFileType>? ToPickerTypes(IReadOnlyList<FileTypeFilter> types)
        => types.Count == 0
            ? null
            : [.. types.Select(type => new FilePickerFileType(type.Name) { Patterns = type.Patterns })];

    /// <summary>
    /// Gets the extension (without the dot) a Save dialog adds when the user types none: that of the first type's
    /// first pattern, e.g. <c>mfcpkg</c> for <c>*.mfcpkg</c>.
    /// </summary>
    /// <param name="types">The types to offer.</param>
    /// <returns>The extension, or <see langword="null"/> when the first pattern names none (such as <c>*.*</c>).</returns>
    internal static string? GetDefaultExtension(IReadOnlyList<FileTypeFilter> types)
    {
        var pattern = types.Count > 0 && types[0].Patterns.Count > 0 ? types[0].Patterns[0] : null;
        var extension = pattern is null ? null : Path.GetExtension(pattern).TrimStart('.');
        return string.IsNullOrEmpty(extension) || extension.Contains('*', StringComparison.Ordinal) ? null : extension;
    }

    private static IStorageProvider GetStorageProvider()
        => Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } window }
            ? window.StorageProvider
            : throw new InvalidOperationException("The file dialogs need the main window to be open.");
}
