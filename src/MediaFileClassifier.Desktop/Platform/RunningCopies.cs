using System.Globalization;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using MediaFileClassifier.Desktop.Notifications;
using MediaFileClassifier.Ui.Shell.Tray;

namespace MediaFileClassifier.Desktop.Platform;

/// <summary>
/// Finds the running copies of the app that use the same data folder, and asks them something (D1341). Each copy listens
/// on a named pipe of its own (<see cref="CopyRequestServer"/>), which Windows removes with the process, so a copy that
/// crashed leaves nothing behind. Only the same Windows user can connect.
/// </summary>
internal static class RunningCopies
{
    private const string PipeFolder = @"\\.\pipe\";

    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(20);

    // A copy answers on its UI thread, which can be busy for a moment.
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Shows the window that was hidden last among the copies with this data folder.
    /// </summary>
    /// <param name="dataDirectory">The data folder.</param>
    /// <param name="timeout">How long to wait for each answer.</param>
    /// <returns><see langword="true"/> when a window was shown, so this process has nothing left to do.</returns>
    public static bool TryShowHiddenWindow(string dataDirectory, TimeSpan? timeout = null)
    {
        var hidden = AskAll(dataDirectory, HiddenSinceRequest.RequestName, argument: null, timeout)
            .Select(answer => (answer.Pipe, Since: long.TryParse(answer.Answer, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ? ticks : 0))
            .OrderByDescending(copy => copy.Since);
        return hidden.Any(copy => Ask(copy.Pipe, ShowHiddenWindowRequest.RequestName, argument: null, timeout) is not null);
    }

    /// <summary>
    /// Hands a clicked Windows notification to a running copy: to one that has its library open if there is one, else to any.
    /// </summary>
    /// <param name="dataDirectory">The data folder.</param>
    /// <param name="launch">The click.</param>
    /// <param name="starting">Set once a copy that is starting listens, or <see langword="null"/> when none is.</param>
    /// <param name="timeout">How long to wait for each answer.</param>
    /// <returns><see langword="true"/> when a copy took it, so this process has nothing left to do.</returns>
    public static bool TryOpenNotification(string dataDirectory, NotificationLaunch launch, WaitHandle? starting = null, TimeSpan? timeout = null)
    {
        if (OpenNotification(dataDirectory, launch, timeout))
        {
            return true;
        }

        // Two clicks one after the other: the first started the app, which doesn't listen yet.
        return starting is not null && starting.WaitOne(StartTimeout) && OpenNotification(dataDirectory, launch, timeout);
    }

    /// <summary>
    /// Tells other processes with this data folder that this one is starting, until it listens.
    /// </summary>
    /// <param name="dataDirectory">The data folder.</param>
    /// <param name="otherStarting">Whether another one is starting already.</param>
    /// <returns>To set once this process listens, or <see langword="null"/> when Windows refuses.</returns>
    public static EventWaitHandle? AnnounceStart(string dataDirectory, out bool otherStarting)
    {
        otherStarting = false;
        try
        {
            var starting = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\" + Prefix(dataDirectory) + "starting", out var isFirst);
            otherStarting = !isFirst;
            return starting;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            return null;
        }
    }

    private static bool OpenNotification(string dataDirectory, NotificationLaunch launch, TimeSpan? timeout)
    {
        // One after the other, so that only one of them takes it.
        var copies = Find(dataDirectory);
        var argument = launch.ToString();
        return (launch.Library is not null && copies.Any(copy => Ask(copy, OpenNotificationHereRequest.RequestName, argument, timeout) is not null))
            || copies.Any(copy => Ask(copy, OpenNotificationRequest.RequestName, argument, timeout) is not null);
    }

    /// <summary>
    /// Asks every running copy with this data folder.
    /// </summary>
    /// <param name="dataDirectory">The data folder.</param>
    /// <param name="request">The name of an <see cref="ICopyRequestHandler"/>.</param>
    /// <param name="argument">What to add, or <see langword="null"/>.</param>
    /// <param name="timeout">How long to wait for each answer.</param>
    /// <returns>The copies that answered, with their answers.</returns>
    public static IReadOnlyList<(string Pipe, string Answer)> AskAll(string dataDirectory, string request, string? argument, TimeSpan? timeout = null)
    {
        var answers = Find(dataDirectory).Select(pipe => Task.Run(() => (Pipe: pipe, Answer: Ask(pipe, request, argument, timeout)))).ToArray();
        return [.. Task.WhenAll(answers).GetAwaiter().GetResult().Where(answer => answer.Answer is not null).Select(answer => (answer.Pipe, answer.Answer!))];
    }

    /// <summary>
    /// Asks one running copy.
    /// </summary>
    /// <param name="pipe">Its pipe, from <see cref="AskAll"/>.</param>
    /// <param name="request">The name of an <see cref="ICopyRequestHandler"/>.</param>
    /// <param name="argument">What to add, or <see langword="null"/>.</param>
    /// <param name="timeout">How long to wait.</param>
    /// <returns>The answer, or <see langword="null"/> when the copy declined, is gone or didn't answer in time.</returns>
    public static string? Ask(string pipe, string request, string? argument, TimeSpan? timeout = null)
    {
        // This process was just started by the user, so Windows lets it hand the right to come to the front on.
        if (int.TryParse(pipe[(pipe.LastIndexOf('-') + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var processId))
        {
            _ = NativeMethods.AllowSetForegroundWindow(processId);
        }

        using var cancellation = new CancellationTokenSource(timeout ?? AnswerTimeout);
        try
        {
            return AskAsync(pipe, request, argument, cancellation.Token).GetAwaiter().GetResult();
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// The pipe of a copy.
    /// </summary>
    /// <param name="dataDirectory">Its data folder.</param>
    /// <param name="processId">Its process.</param>
    /// <returns>The pipe's name.</returns>
    internal static string PipeName(string dataDirectory, int processId) =>
        Prefix(dataDirectory) + processId.ToString(CultureInfo.InvariantCulture);

    private static async Task<string?> AskAsync(string pipe, string request, string? argument, CancellationToken cancellationToken)
    {
        await using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
        await CopyMessage.WriteAsync(client, argument is null ? [request] : [request, argument], cancellationToken).ConfigureAwait(false);
        return await CopyMessage.ReadAsync(client, cancellationToken).ConfigureAwait(false) is [var answer, ..] ? answer : null;
    }

    private static string[] Find(string dataDirectory)
    {
        try
        {
            return [.. Directory.EnumerateFiles(PipeFolder, Prefix(dataDirectory) + "*").Select(path => path[PipeFolder.Length..])];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    // Pipe names are visible to every user, so the folder itself is not in it.
    private static string Prefix(string dataDirectory)
    {
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory)).ToUpperInvariant();
        return $"MediaFileClassifier-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder)))[..16]}-";
    }
}
