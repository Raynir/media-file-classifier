using System.Diagnostics;
using System.Globalization;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Infrastructure.Paths;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Desktop.Platform;

/// <summary>
/// Removes the app data folder after the app exits, on Windows (MFC-865, D832).
/// </summary>
/// <remarks>
/// <para>
/// The folder can't be deleted while the app runs: the Serilog file sink keeps today's log open and the AI providers
/// hold the model files. So <see cref="ScheduleRemovalOnExit"/> only remembers the request, and
/// <see cref="StartScheduledRemoval"/>, called by <c>Program.Main</c> after the window closed and the host stopped,
/// starts a hidden <c>cmd.exe</c> that outlives this process. It polls <c>tasklist</c> once a second (a <c>ping</c> to
/// localhost is the delay: <c>timeout</c> refuses to run without console input) until this process id is gone, for
/// at most a minute, then runs <c>rd /s /q</c> on the folder, and once more after two seconds if something (such as
/// a virus scanner) still held a file. If the process is still running after a minute, nothing is deleted. A plain
/// <c>cmd</c> line was chosen over a script file (which would need a code page for non-ASCII paths) or PowerShell
/// (slow to start, and may be restricted by policy).
/// </para>
/// <para>
/// The folder reaches <c>cmd</c> through an environment variable, never on its command line, so no path character
/// (<c>%</c>, <c>&amp;</c>, <c>^</c>, non-ASCII letters) needs quoting or code-page care; the command line holds only
/// the process id. The helper runs in the system folder, so neither its working folder nor a program it starts comes
/// from the folder being deleted. <c>rd /s</c> removes a junction or link inside the folder without following it.
/// </para>
/// <para>
/// Safety: only <see cref="IAppPaths.DataDirectory"/> is ever deleted, and only when <see cref="CheckFolder"/> accepts
/// it (not empty, not a root, not the user profile, the local application data folder or another system folder, nor
/// a folder that contains one of them or the app itself; the default <c>%LOCALAPPDATA%\MediaFileClassifier</c>
/// unless the user chose another with <c>--data-dir</c>), when it isn't a link itself, and when no library is in it:
/// neither a library the app knows nor any <c>library.db</c> found inside. A library inside refuses the whole removal
/// rather than skipping that subfolder, so nothing is deleted around it. The checks run when the user asks, when the
/// removal is scheduled, and again right before the helper starts.
/// </para>
/// </remarks>
internal sealed partial class WindowsAppDataRemover : IAppDataRemover
{
    /// <summary>
    /// The environment variable that gives the helper the folder to delete.
    /// </summary>
    internal const string FolderVariable = "MFC_REMOVE_APP_DATA";

    /// <summary>
    /// The helper's own variable, set once the app's process has exited.
    /// </summary>
    internal const string ExitedVariable = "MFC_APP_EXITED";

    /// <summary>
    /// How many seconds the helper waits for this process to exit before it gives up without deleting anything.
    /// </summary>
    internal const int MaxWaitSeconds = 60;

    private readonly string dataDirectory;
    private readonly bool isOverride;
    private readonly SystemFolders folders;
    private readonly ILogger<WindowsAppDataRemover> logger;
    private readonly Action<ProcessStartInfo> start;
    private volatile bool scheduled;

    /// <summary>
    /// Initializes a new instance of the <see cref="WindowsAppDataRemover"/> class.
    /// </summary>
    /// <param name="paths">Per-user app folders; only its data folder is ever deleted.</param>
    /// <param name="isOverride">Whether the user chose the data folder with <c>--data-dir</c> (or the smoke tool did).</param>
    /// <param name="logger">Logger.</param>
    /// <param name="folders">The folders that are never deleted, or <see langword="null"/> for this machine's.</param>
    /// <param name="start">Starts the helper, or <see langword="null"/> to start a process; tests record it instead.</param>
    public WindowsAppDataRemover(
        IAppPaths paths,
        bool isOverride,
        ILogger<WindowsAppDataRemover> logger,
        SystemFolders? folders = null,
        Action<ProcessStartInfo>? start = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        dataDirectory = paths.DataDirectory;
        this.isOverride = isOverride;
        this.folders = folders ?? SystemFolders.Current();
        this.logger = logger;
        this.start = start ?? StartAndForget;
    }

    /// <summary>
    /// Gets a value indicating whether removal is scheduled for when the app exits.
    /// </summary>
    public bool IsScheduled => scheduled;

    /// <inheritdoc />
    public AppDataRemovalCheck Check(IReadOnlyCollection<string> libraryFolders)
    {
        ArgumentNullException.ThrowIfNull(libraryFolders);

        if (CheckFolder(dataDirectory, isOverride, folders) is not { } folder || IsLink(folder))
        {
            LogUnsafeFolder(dataDirectory);
            return new AppDataRemovalCheck(AppDataRemovalStatus.UnsafeFolder);
        }

        if (FindLibraryInside(folder, libraryFolders) is { } library)
        {
            LogLibraryInside(folder, library);
            return new AppDataRemovalCheck(AppDataRemovalStatus.LibraryInside, library);
        }

        return AppDataRemovalCheck.Allowed;
    }

    /// <inheritdoc />
    public AppDataRemovalCheck ScheduleRemovalOnExit(IReadOnlyCollection<string> libraryFolders)
    {
        var check = Check(libraryFolders);
        if (check.Status == AppDataRemovalStatus.Allowed)
        {
            scheduled = true;
            LogScheduled(dataDirectory);
        }

        return check;
    }

    /// <summary>
    /// Starts the helper that deletes the data folder once this process has exited, if removal was scheduled and the
    /// folder still passes the checks. Call it last, after the window closed and the host stopped.
    /// </summary>
    public void StartScheduledRemoval()
    {
        if (!scheduled)
        {
            return;
        }

        // The known libraries were checked when the removal was scheduled; the folder and a library.db in it again now.
        if (Check([]).Status != AppDataRemovalStatus.Allowed || CheckFolder(dataDirectory, isOverride, folders) is not { } folder)
        {
            return;
        }

        var processId = Environment.ProcessId;
        var startInfo = new ProcessStartInfo(Path.Combine(folders.System, "cmd.exe"), BuildHelperArguments(processId))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = folders.System,
        };
        startInfo.Environment[FolderVariable] = folder;
        try
        {
            start(startInfo);
            LogHelperStarted(folder, processId);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            LogHelperFailed(exception, folder);
        }
    }

    /// <summary>
    /// Builds the helper's <c>cmd.exe</c> arguments: wait for the process to exit, then delete the folder named by
    /// <see cref="FolderVariable"/>.
    /// </summary>
    /// <param name="processId">This process's id.</param>
    /// <param name="maxWaitSeconds">How long to wait for the process to exit before giving up without deleting.</param>
    /// <returns>The arguments.</returns>
    internal static string BuildHelperArguments(int processId, int maxWaitSeconds = MaxWaitSeconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxWaitSeconds);

        // The tools are named by full path, so another find.exe or ping.exe on the PATH (Git's, say) is never run.
        const string Tools = "\"%SystemRoot%\\System32\\";
        const string Folder = $"\"%{FolderVariable}%\"";
        const string Delay = $"{Tools}ping.exe\" -n 2 127.0.0.1 >nul";
        var pid = processId.ToString(CultureInfo.InvariantCulture);
        var seconds = maxWaitSeconds.ToString(CultureInfo.InvariantCulture);

        // "Still running": the process id is in tasklist's table. One second's wait per round while it is; once it isn't,
        // the exited flag is set and the remaining rounds do nothing (cmd can't leave a for loop, but "if defined" reads
        // the variable as it is now). Only a set flag deletes: after the last round without it, the helper just ends.
        var running = $"{Tools}tasklist.exe\" /fi \"PID eq {pid}\" /nh | {Tools}find.exe\" \" {pid} \" >nul";
        return $"/d /q /s /c \"set \"{ExitedVariable}=\""
            + $" & (for /l %i in (1,1,{seconds}) do @if not defined {ExitedVariable} (({running} && {Delay}) || set \"{ExitedVariable}=1\"))"
            + $" & if defined {ExitedVariable} if defined {FolderVariable} (rd /s /q {Folder} & if exist {Folder} ({Delay} & {Delay} & rd /s /q {Folder}))\"";
    }

    /// <summary>
    /// Checks the data folder against the folders that are never deleted.
    /// </summary>
    /// <param name="dataDirectory">The data folder.</param>
    /// <param name="isOverride">Whether the user chose it with <c>--data-dir</c>; otherwise only the default folder is accepted.</param>
    /// <param name="folders">The folders that are never deleted.</param>
    /// <returns>The data folder's full path without a trailing separator, or <see langword="null"/> when it may not be deleted.</returns>
    internal static string? CheckFolder(string? dataDirectory, bool isOverride, SystemFolders folders)
    {
        ArgumentNullException.ThrowIfNull(folders);

        if (string.IsNullOrWhiteSpace(dataDirectory) || !Path.IsPathFullyQualified(dataDirectory))
        {
            return null;
        }

        var folder = Normalize(dataDirectory);
        if (folder.Length == 0 || string.Equals(folder, Normalize(Path.GetPathRoot(folder) ?? string.Empty), StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // A system folder, or a folder that contains one (or the app itself), is never deleted.
        if (folders.Protected.Any(entry => !string.IsNullOrWhiteSpace(entry) && IsSameOrInside(Normalize(entry), folder)))
        {
            return null;
        }

        if (!isOverride)
        {
            var expected = string.IsNullOrWhiteSpace(folders.LocalApplicationData)
                ? null
                : Normalize(Path.Combine(folders.LocalApplicationData, AppPaths.AppFolderName));
            if (!string.Equals(folder, expected, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        return folder;
    }

    private static bool IsSameOrInside(string path, string folder) =>
        string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var full = Path.GetFullPath(path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar));
        var root = Path.GetPathRoot(full) ?? string.Empty;
        return full.Length > root.Length ? Path.TrimEndingDirectorySeparator(full) : full;
    }

    private static bool IsLink(string folder)
    {
        try
        {
            var info = new DirectoryInfo(folder);
            return info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static string? FindLibraryInside(string folder, IReadOnlyCollection<string> libraryFolders)
    {
        foreach (var library in libraryFolders)
        {
            if (!string.IsNullOrWhiteSpace(library) && Path.IsPathFullyQualified(library) && IsSameOrInside(Normalize(library), folder))
            {
                return library;
            }
        }

        if (!Directory.Exists(folder))
        {
            return null;
        }

        // Any library database in the folder, also one the app doesn't remember any more.
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        try
        {
            return Directory.EnumerateFiles(folder, LibraryLayout.DatabaseFileName, options).Select(Path.GetDirectoryName).FirstOrDefault();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A folder that can't be read in full might hide a library: refuse.
            return folder;
        }
    }

    private static void StartAndForget(ProcessStartInfo startInfo)
    {
        using var process = Process.Start(startInfo);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The app data folder {Folder} may not be removed (a root, a system folder or not the app's folder)")]
    private partial void LogUnsafeFolder(string folder);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The app data folder {Folder} is not removed: the library {Library} is inside it")]
    private partial void LogLibraryInside(string folder, string library);

    [LoggerMessage(Level = LogLevel.Information, Message = "The app data folder {Folder} will be removed after the app exits")]
    private partial void LogScheduled(string folder);

    [LoggerMessage(Level = LogLevel.Information, Message = "Started the helper that removes {Folder} once process {ProcessId} has exited")]
    private partial void LogHelperStarted(string folder, int processId);

    [LoggerMessage(Level = LogLevel.Error, Message = "The helper that removes the app data folder {Folder} couldn't be started")]
    private partial void LogHelperFailed(Exception exception, string folder);
}

/// <summary>
/// The folders the app data removal never deletes, nor a folder that contains one (MFC-865).
/// </summary>
/// <param name="LocalApplicationData">The local application data folder, parent of the default data folder.</param>
/// <param name="System">The system folder, where the helper runs.</param>
/// <param name="Protected">Every folder that is never deleted, nor any folder that contains one.</param>
internal sealed record SystemFolders(string LocalApplicationData, string System, IReadOnlyList<string> Protected)
{
    /// <summary>
    /// Gets this machine's folders: the user profile and its known folders, the Windows and program folders, the
    /// temporary folder and the app's own folder.
    /// </summary>
    /// <returns>The folders.</returns>
    public static SystemFolders Current()
    {
        var localApplicationData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Environment.SpecialFolder[] known =
        [
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.MyPictures,
            Environment.SpecialFolder.MyVideos,
            Environment.SpecialFolder.MyMusic,
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
        ];
        List<string> protectedFolders = [.. known.Select(Environment.GetFolderPath), Path.GetTempPath(), AppContext.BaseDirectory];
        return new SystemFolders(localApplicationData, Environment.SystemDirectory, protectedFolders);
    }
}
