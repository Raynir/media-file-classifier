using System.ComponentModel;
using System.Diagnostics;
using MediaFileClassifier.Infrastructure.Abstractions.Playback;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Files;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;

namespace MediaFileClassifier.Desktop.Platform;

/// <summary>
/// Finds VLC, mpv and MPC-HC on Windows (App Paths, then Program Files, then PATH for mpv) and starts a player (E14-S10).
/// </summary>
internal sealed partial class WindowsExternalPlayers : IExternalPlayers
{
    private const string AppPathsKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\";

    private readonly Func<string, string?> appPath;
    private readonly IReadOnlyList<string> programFolders;
    private readonly Func<string?> searchPath;
    private readonly ILogger logger;

    public WindowsExternalPlayers(ILogger<WindowsExternalPlayers>? logger = null)
        : this(
            ReadAppPath,
            [
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            ],
            () => Environment.GetEnvironmentVariable("PATH"),
            logger)
    {
    }

    internal WindowsExternalPlayers(
        Func<string, string?> appPath,
        IReadOnlyList<string> programFolders,
        Func<string?> searchPath,
        ILogger<WindowsExternalPlayers>? logger = null)
    {
        this.appPath = appPath;
        this.programFolders = programFolders;
        this.searchPath = searchPath;
        this.logger = logger ?? NullLogger<WindowsExternalPlayers>.Instance;
    }

    /// <inheritdoc />
    public string? Find(VideoPlayerKind kind)
    {
        string[] names = kind switch
        {
            VideoPlayerKind.Vlc => ["vlc.exe"],
            VideoPlayerKind.Mpv => ["mpv.exe"],
            VideoPlayerKind.Mpchc => ["mpc-hc64.exe", "mpc-hc.exe"],
            _ => [],
        };
        string[] folders = kind switch
        {
            VideoPlayerKind.Vlc => [@"VideoLAN\VLC"],
            VideoPlayerKind.Mpv => ["mpv", "MPV Player"],
            VideoPlayerKind.Mpchc => ["MPC-HC", @"K-Lite Codec Pack\MPC-HC64"],
            _ => [],
        };

        var registered = names.Select(name => appPath(name)?.Trim().Trim('"'));
        var installed = programFolders.Where(root => root.Length > 0)
            .SelectMany(root => folders.SelectMany(folder => names.Select(name => Path.Combine(root, folder, name))));
        var onPath = kind != VideoPlayerKind.Mpv
            ? []
            : (searchPath() ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .SelectMany(folder => names.Select(name => Path.Combine(folder.Trim('"'), name)));
        return registered.Concat(installed).Concat(onPath).FirstOrDefault(path => path is not null && Exists(path));
    }

    /// <inheritdoc />
    public bool Exists(string programPath) => ProgramPath(programPath) is { } path && File.Exists(path);

    /// <inheritdoc />
    public Task<ExternalPlayerStart> StartAsync(ExternalPlayerLaunch launch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(launch);

        var video = LocalFolder.GetFullPath(launch.Video);
        return Task.Run(() => Start(launch, video), cancellationToken);
    }

    /// <summary>
    /// Makes what to start: the program itself, with each argument on its own.
    /// </summary>
    /// <param name="programPath">The program's full path.</param>
    /// <param name="arguments">The filled in arguments.</param>
    /// <returns>The start info.</returns>
    internal static ProcessStartInfo CreateStartInfo(string programPath, IEnumerable<string> arguments)
    {
        var startInfo = new ProcessStartInfo(programPath) { UseShellExecute = false };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    // Only an .exe named in full: Windows runs a .bat or .cmd through its shell, which reads the arguments again, and a
    // relative name is looked for in other folders. GetFullPath drops the trailing dots and spaces Windows ignores.
    private static string? ProgramPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0') || !Path.IsPathFullyQualified(path))
        {
            return null;
        }

        var full = Path.GetFullPath(path);
        return string.Equals(Path.GetExtension(full), ".exe", StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static string? ReadAppPath(string name)
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = hive.OpenSubKey(AppPathsKey + name);
            if (key?.GetValue(null) is string path && path.Length > 0)
            {
                return path;
            }
        }

        return null;
    }

    private ExternalPlayerStart Start(ExternalPlayerLaunch launch, string video)
    {
        if (!File.Exists(video))
        {
            throw new FileNotFoundException("The video to open doesn't exist.", video);
        }

        if (ProgramPath(launch.ProgramPath) is not { } program
            || ExternalPlayerTemplate.Check(launch.Arguments).Problem != ExternalPlayerTemplateProblem.None)
        {
            return ExternalPlayerStart.CouldNotStart;
        }

        if (!File.Exists(program))
        {
            return ExternalPlayerStart.ProgramNotFound;
        }

        try
        {
            using var process = Process.Start(CreateStartInfo(program, ExternalPlayerTemplate.Fill(launch.Arguments, video, launch.Start)));
            return ExternalPlayerStart.Started;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            LogStartFailed(logger, program, ex);
            return ExternalPlayerStart.CouldNotStart;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't start the player {Program}")]
    private static partial void LogStartFailed(ILogger logger, string program, Exception exception);
}
