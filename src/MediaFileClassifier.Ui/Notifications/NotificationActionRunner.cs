using MediaFileClassifier.Infrastructure.Abstractions.Files;
using MediaFileClassifier.Infrastructure.Abstractions.Platform;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.UseCases.Common.Notifications;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Ui.Notifications;

/// <summary>
/// Runs the button of a notification, wherever it is shown (E15-S02-T01): in a toast or from the history.
/// </summary>
/// <param name="commands">Holds the application commands.</param>
/// <param name="platform">Shows files in the file manager, or <see langword="null"/> when there's none.</param>
/// <param name="logger">Logger.</param>
public sealed partial class NotificationActionRunner(
    CommandRegistry commands,
    IPlatformServices? platform = null,
    ILogger<NotificationActionRunner>? logger = null)
{
    private readonly ILogger log = logger ?? NullLogger<NotificationActionRunner>.Instance;

    /// <summary>
    /// Runs a button's action.
    /// </summary>
    /// <param name="action">The button.</param>
    /// <returns>A task that completes when the action has run.</returns>
    public async Task RunAsync(NotificationAction action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (action.Run is { } run)
        {
            await run();
        }
        else if (action.FilePath is { } path)
        {
            await ShowFileAsync(path);
        }
        else if (commands.TryGet(action.CommandId, out var command))
        {
            await command.ExecuteAsync();
        }
    }

    private async Task ShowFileAsync(string path)
    {
        if (platform is not { CanRevealInFileExplorer: true } || Path.GetDirectoryName(path) is not { Length: > 0 } folder)
        {
            return;
        }

        try
        {
            await platform.RevealInFileExplorerAsync(new FileLocation(new FolderHandle(folder, Path.GetFileName(folder)), Path.GetFileName(path)));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogShowFailed(log, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't show the file of a notification in the file manager")]
    private static partial void LogShowFailed(ILogger logger, Exception exception);
}
