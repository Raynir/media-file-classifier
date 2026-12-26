using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Browsing.ItemLocation;
using MediaFileClassifier.UseCases.Pairs.GetPairedFiles;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.ViewModels.Details;

/// <summary>
/// The paired RAW files of the item in the details panel (E03-S08, MFC-675). The RAW files are hidden from the
/// lists, so this is where the user learns that they exist.
/// </summary>
/// <param name="sender">Sends the queries.</param>
/// <param name="localizer">UI strings.</param>
/// <param name="platform">Shows a file in its folder, or <see langword="null"/> where that isn't possible.</param>
/// <param name="logger">Logs a read or a reveal that failed.</param>
public sealed partial class PairedFilesViewModel(
    ISender sender,
    Localizer localizer,
    IPlatformServices? platform = null,
    ILogger<PairedFilesViewModel>? logger = null) : ViewModelBase
{
    private readonly ILogger log = logger ?? (ILogger)NullLogger.Instance;
    private int loads;
    private Id<MediaItem>? shown;

    /// <summary>
    /// Gets the files, empty for an item without a pair.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFiles))]
    public partial IReadOnlyList<PairedFileRow> Files { get; private set; } = [];

    /// <summary>
    /// Gets the heading of the section.
    /// </summary>
    [ObservableProperty]
    public partial string Header { get; private set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether the section shows.
    /// </summary>
    public bool HasFiles => Files.Count > 0;

    /// <summary>
    /// Reads the files of an item. A newer call takes over.
    /// </summary>
    /// <param name="itemId">The item, or <see langword="null"/> for none.</param>
    /// <returns>A task that completes when the section is up to date.</returns>
    public async Task LoadAsync(Id<MediaItem>? itemId)
    {
        var load = ++loads;

        // Another item's files must not stay, with their buttons, while the query runs.
        if (itemId != shown)
        {
            shown = itemId;
            Files = [];
        }

        if (itemId is not { } id)
        {
            Files = [];
            return;
        }

        try
        {
            var files = await sender.Send(new GetPairedFilesQuery(id));
            IReadOnlyList<ItemLocation> locations = files.Count == 0 ? [] : await sender.Send(new GetItemLocationsQuery([.. files.Select(file => file.Id)]));
            if (load != loads)
            {
                return;
            }

            Header = localizer.Get(files.Count == 1 ? "Details_PairedRaw_One" : "Details_PairedRaw_Other");
            Files = [.. files.Select(file => Row(file, locations.FirstOrDefault(location => location.ItemId == file.Id)))];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (load == loads)
            {
                Files = [];
            }

            LogReadFailed(log, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't read the paired files")]
    private static partial void LogReadFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't show a paired file in its folder")]
    private static partial void LogRevealFailed(ILogger logger, Exception exception);

    private PairedFileRow Row(PairedFile file, ItemLocation? location)
    {
        var size = Format.FileSize(file.SizeBytes);
        var canReveal = platform?.CanRevealInFileExplorer == true;

        // An unplugged drive or a gone file has nothing to show.
        var available = location is { Availability: ItemAvailability.Available };
        return new PairedFileRow(
            file.FileName,
            file.IsMissing ? $"{size} · {localizer.Get("Tile_Badge_Missing")}" : size,
            canReveal,
            new AsyncRelayCommand(() => RevealAsync(location!), () => canReveal && available && !file.IsMissing));
    }

    private async Task RevealAsync(ItemLocation location)
    {
        // Buttons run the command without a caller to catch, so a failure is logged, not thrown.
        try
        {
            if (platform is not null)
            {
                await platform.RevealInFileExplorerAsync(location.Location);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRevealFailed(log, ex);
        }
    }
}

/// <summary>
/// One paired file in the details panel.
/// </summary>
/// <param name="Name">The file name.</param>
/// <param name="Detail">The size, and "Missing" when the file is gone.</param>
/// <param name="CanShowInFolder">Whether the platform can show files in their folder.</param>
/// <param name="ShowInFolderCommand">Shows the file in its folder.</param>
public sealed record PairedFileRow(string Name, string Detail, bool CanShowInFolder, IAsyncRelayCommand ShowInFolderCommand);
