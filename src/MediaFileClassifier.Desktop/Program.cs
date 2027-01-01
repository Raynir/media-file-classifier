using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Logging;
using MediaFileClassifier.Desktop.Diagnostics;
using MediaFileClassifier.Desktop.Notifications;
using MediaFileClassifier.Desktop.Platform;
using MediaFileClassifier.Infrastructure;
using MediaFileClassifier.Infrastructure.AI;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Infrastructure.Abstractions.Capabilities;
using MediaFileClassifier.Infrastructure.Abstractions.Diagnostics;
using MediaFileClassifier.Infrastructure.Abstractions.Hardware;
using MediaFileClassifier.Infrastructure.Abstractions.Jobs;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Infrastructure.Abstractions.Search;
using MediaFileClassifier.Infrastructure.DataAccess;
using MediaFileClassifier.Infrastructure.Diagnostics;
using MediaFileClassifier.Infrastructure.Jobs;
using MediaFileClassifier.Infrastructure.Media;
using MediaFileClassifier.Infrastructure.Paths;
using MediaFileClassifier.Infrastructure.Playback;
using MediaFileClassifier.Infrastructure.Search;
using MediaFileClassifier.Ui;
using MediaFileClassifier.Ui.About;
using MediaFileClassifier.Ui.Processing;
using MediaFileClassifier.UseCases;
using MediaFileClassifier.UseCases.Common.Notifications;
using MediaFileClassifier.UseCases.Embeddings;
using MediaFileClassifier.UseCases.Libraries.CheckFolderAvailability;
using MediaFileClassifier.UseCases.Monitoring;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Velopack;

namespace MediaFileClassifier.Desktop;

/// <summary>
/// The desktop entry point and composition root.
/// </summary>
internal static partial class Program
{
    // String values are written in double quotes ({Message}, not {Message:lj}), so a report can tell where a path or a
    // name ends when it removes them (E19-S08-T02). The time format is the one LogFileReader reads.
    private const string LogOutputTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message}{NewLine}{Exception}";

    [STAThread]
    public static int Main(string[] args)
    {
        // First, before anything else runs (D830): the installer starts the app with --veloapp-* hook arguments during
        // install, update and uninstall, and Run() handles those and exits. A normal start returns at once.
        VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ => NotificationStart.RemoveInstalled())

            // Installing a downloaded update ends every running copy, so it waits until there is none (MFC-1249).
            .SetAutoApplyOnStartup(Updates.UpdateAtStart.IsAllowed(args, new Updates.WindowsRunningAppCopies()))
            .Run();

        // Windows starts the app for a click on one of its notifications (D1351), in its system folder and without --data-dir.
        var notificationStart = NotificationStart.Read(args);
        if (notificationStart.ExitCode is { } notificationExitCode)
        {
            return notificationExitCode;
        }

        args = notificationStart.Arguments;
        if (notificationStart.Launch is not null)
        {
            Environment.CurrentDirectory = AppContext.BaseDirectory;
        }

        var appPaths = DataDirectoryArgument(args) is { } dataDirectory ? new AppPaths(dataDirectory) : new AppPaths();
        var defaultPaths = appPaths;
        int? smokeExitCode = null;
        StartSmoke(args, ref appPaths, ref smokeExitCode);

        // Removing app data (MFC-865) accepts another folder than %LOCALAPPDATA%\MediaFileClassifier only when the user
        // chose it with --data-dir, or the smoke tool gave the run its own.
        var dataDirectoryChosen = DataDirectoryArgument(args) is not null || !ReferenceEquals(appPaths, defaultPaths);
        if (smokeExitCode is { } usageError)
        {
            return usageError;
        }

        // Starting the app again brings back a copy that is hidden in the system tray, and this process ends (D1341).
        // Before the log and the unclean-exit marker, which this process then doesn't need. A smoke or benchmark run is its own.
        var isSmoke = !ReferenceEquals(appPaths, defaultPaths);
        // A click on a notification goes to a running copy, or one that is starting. If none takes it, this process opens it.
        EventWaitHandle? starting = null;
        if (!isSmoke && !args.Contains("--benchmark"))
        {
            starting = RunningCopies.AnnounceStart(appPaths.DataDirectory, out var otherStarting);
            if (notificationStart.Launch is { } launch
                ? RunningCopies.TryOpenNotification(appPaths.DataDirectory, launch, otherStarting ? starting : null)
                : RunningCopies.TryShowHiddenWindow(appPaths.DataDirectory))
            {
                return 0;
            }
        }

        var logConfiguration = new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.FromLogContext()
            .WriteTo.File(
                Path.Combine(appPaths.LogsDirectory, "mfc-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                outputTemplate: LogOutputTemplate);
        AddSmokeLogSink(logConfiguration);
        Log.Logger = logConfiguration.CreateLogger();

        // The unclean-exit marker (E19-S08-T01, D851): written now, removed on every clean exit below. A marker left by
        // an earlier run that is no longer running means that run crashed or was killed; the UI offers its report.
        var runMarker = new FileRunMarker(appPaths, TimeProvider.System);
        runMarker.Begin(AppVersion.Current.Text);

        try
        {
            var builder = Host.CreateApplicationBuilder(args);
            // Before AddInfrastructure, which registers the system clock only if there is none.
            AddSmokeServices(builder.Services);
            builder.Services
                .AddSerilog()
                .AddSingleton<IAppPaths>(appPaths)
                .AddSingleton<IRunMarker>(runMarker)
                .AddSingleton(provider => new WindowsAppDataRemover(
                    appPaths, dataDirectoryChosen, provider.GetRequiredService<ILogger<WindowsAppDataRemover>>()))
                .AddSingleton<IAppDataRemover>(provider => provider.GetRequiredService<WindowsAppDataRemover>())
                .AddSingleton<MediaFileClassifier.Infrastructure.Abstractions.Updates.IAppUpdater>(provider => CreateUpdater(args, provider))
                .AddSingleton<MediaFileClassifier.Infrastructure.Abstractions.Updates.IRunningAppCopies>(new Updates.WindowsRunningAppCopies())
                .AddSingleton(notificationStart)
                .AddDesktopPlatform()
                .AddInfrastructure()
                .AddAi()
                .AddDataAccess()
                .AddJobs()
                .AddMedia()
                .AddPlayback()
                .AddSearch()
                .AddUseCases()
                .AddUi()
                .Configure<ConsoleLifetimeOptions>(options => options.SuppressStatusMessages = true);

            using var host = builder.Build();
            var loggerFactory = host.Services.GetRequiredService<ILoggerFactory>();
            var logger = loggerFactory.CreateLogger(typeof(Program).FullName!);
            StartupInfo.Log(logger);
            StartupInfo.LogHardware(logger, host.Services.GetRequiredService<IHardwareInfo>());
            GlobalExceptionHandlers.Install(logger);
            if (runMarker.Problem is { } markerProblem)
            {
                logger.LogWarning("The unclean-exit marker couldn't be written or read: {Problem}", markerProblem);
            }

            Logger.Sink = new AvaloniaLogSink(loggerFactory);
            StageNames.Logger = loggerFactory.CreateLogger(typeof(StageNames).FullName!);
            host.Services.GetRequiredService<ICapabilityService>().RefreshAsync().GetAwaiter().GetResult();

            // The model catalogue is checked at startup, so a malformed one fails here, not at a user's download (E06-S12).
            host.Services.GetRequiredService<IModelCatalog>();

            // The user's OpenAI-compatible endpoints become providers at startup (E17-S02).
            host.Services.GetRequiredService<IAiEndpointService>();

            // The search index loads the open library's vectors in the background from its first use (D067).
            host.Services.GetRequiredService<ISearchIndex>();

            // Search switches to a new embedding model once enough items have its vectors (E06-S07-T05).
            host.Services.GetRequiredService<EmbeddingModelMigration>();

            // Folder statuses follow drives and shares coming and going (E14-S07-T04).
            host.Services.GetRequiredService<FolderAvailabilityMonitor>().Start();

            // Tells how a tag operation ended, also one that a restart goes on with (MFC-500).
            host.Services.GetRequiredService<MediaFileClassifier.Ui.Tags.TagOperationMonitor>();

            // Results and problems are kept in the notification history, and old ones are removed (E15-S02).
            _ = host.Services.GetRequiredService<NotificationHistory>().StartAsync();

            // Finished imports, rescans and analysis jobs are recorded in the activity log (E15-S04).
            host.Services.GetRequiredService<MediaFileClassifier.UseCases.Activity.ActivityJobRecorder>().Start();

            // Videos and pictures imported while their decoder was missing are redone once it is available (MFC-1157, E03-S08).
            host.Services.GetRequiredService<MediaFileClassifier.UseCases.Maintenance.RedoOnDecoderAvailable>().Start();

            // RAW files are paired with their JPEG or HEIC as files are imported, moved and removed (E03-S08-T06).
            host.Services.GetRequiredService<MediaFileClassifier.UseCases.Pairs.ItemPairMaintainer>().Start();
            host.Services.GetRequiredService<MediaFileClassifier.UseCases.Sidecars.SidecarSynchronizer>().Start();

            // Exact duplicate groups follow the items as they are imported, changed and removed (E12-S01-T02).
            host.Services.GetRequiredService<MediaFileClassifier.UseCases.Duplicates.DuplicateGroupMaintainer>().Start();

            // The edit history is kept as long as the library says (E07-S07-T03).
            host.Services.GetRequiredService<MediaFileClassifier.UseCases.Metadata.History.Pruning.MetadataHistoryPruner>().Start();

            // New and changed files in the Online folders are noticed while the app runs (E04-S01).
            host.Services.GetRequiredService<FolderWatchManager>().Start();

            // Folders in Poll mode, such as network shares, get a quick sync at the poll interval (E04-S05-T02).
            host.Services.GetRequiredService<MediaFileClassifier.UseCases.Monitoring.FolderPoller>().Start();

            if (args.Contains("--benchmark"))
            {
                var benchmarkExitCode = RunBenchmark(host.Services, logger);
                runMarker.MarkCleanExit();
                return benchmarkExitCode;
            }

            // Changes made while the app was closed are picked up once the watchers run (E04-S03). Not for a benchmark
            // run, which only times the analyzers (MFC-1042).
            host.Services.GetRequiredService<MediaFileClassifier.UseCases.Monitoring.QuickSyncStarter>().Start();

            // The published model catalogue is fetched in the background and applies from the next start (E19-S03-T01).
            host.Services.GetRequiredService<MediaFileClassifier.Infrastructure.AI.Models.ModelCatalogUpdater>().Start();

            _ = host.Services.GetRequiredService<WindowsNotifications>().RegisterAsync();
#if DEBUG
            NotificationDemo.Start(args, host.Services);
#endif

            UiCommandLine.Apply(args, host.Services);

            host.Start();

            // This thread becomes the UI thread. Above normal, Windows gives it a processor before the analysis threads,
            // so the window stays responsive while models run on the CPU (MFC-1163).
            Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
            var exitCode = BuildAvaloniaApp(host.Services)
                .StartWithClassicDesktopLifetime(args, lifetime =>
                {
                    SimulateCrashIfRequested(lifetime, args);
                    host.Services.GetRequiredService<WindowsVolumeWatcher>().Attach(lifetime);
                    host.Services.GetRequiredService<WindowsEjectNotifications>().Attach(lifetime);

                    // Before the power status: both hear of a wake-up, and the time asleep must not count as idle by then.
                    host.Services.GetRequiredService<WindowsUserActivityMonitor>().Attach(lifetime);
                    host.Services.GetRequiredService<WindowsPowerStatus>().Attach(lifetime);
                    host.Services.GetRequiredService<WindowsAnimationSettings>().Attach(lifetime);
                    if (!isSmoke)
                    {
                        host.Services.GetRequiredService<CopyRequestServer>().Attach(lifetime);
                        lifetime.Startup += (_, _) => starting?.Set();
                    }

                    notificationStart.Foreground?.HandOverTo(lifetime);

                    AttachSmoke(lifetime, host.Services);
                });

            // Before the services are disposed: new items that still wait to be analyzed are queued with them. Quitting has
            // stopped the jobs already, but a shutdown that skips its confirmation hasn't. Not on this thread, which would wait for itself.
            Task.Run(() => host.Services.GetRequiredService<IJobSystem>().StopAsync()).GetAwaiter().GetResult();
            host.StopAsync().GetAwaiter().GetResult();

            // The result of a job that ended just now is still saved; this takes two seconds at most.
            Task.Run(() => host.Services.GetRequiredService<NotificationHistory>().FlushAsync()).GetAwaiter().GetResult();

            // A clean exit: the next start offers no crash report. The update restart (E19-S05) is one too (D851). A
            // downloaded update is then applied by the installer once this process has exited, and Restart now starts
            // the new version (E19-S05-T02, D839). Last of all: nothing of the app runs after it.
            Updates.UpdateExit.CompleteCleanExit(runMarker, host.Services.GetRequiredService<MediaFileClassifier.UseCases.Updates.UpdateService>());

            // "Remove app data" (MFC-865): the folder is deleted by a helper once this process has exited.
            host.Services.GetRequiredService<WindowsAppDataRemover>().StartScheduledRemoval();
            logger.LogInformation("Exited with code {ExitCode}", exitCode);
            return exitCode;
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "The app failed to start or stopped unexpectedly");
            return 1;
        }
        finally
        {
            Log.CloseAndFlush();
            FinishSmoke();
        }
    }

    /// <summary>
    /// With <c>--benchmark</c>, times the AI analyzers on this machine, prints a table, saves the results for the
    /// progress estimate, and exits without opening the window (E06-S08-T04).
    /// </summary>
    private static int RunBenchmark(IServiceProvider services, Microsoft.Extensions.Logging.ILogger logger)
    {
        AttachParentConsole();
        var progress = new Progress<string>(line =>
        {
            Console.WriteLine(line);
            logger.LogInformation("Benchmark: {Line}", line);
        });
        var report = services.GetRequiredService<IBenchmarkRunner>().RunAsync(progress, CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine($"Machine: {report.Machine}");
        Console.WriteLine($"{"Analyzer",-14}{"Tier",-10}{"Provider",-10}{"Items/s",8}");
        foreach (var entry in report.Entries)
        {
            Console.WriteLine($"{entry.Analyzer,-14}{entry.TierId,-10}{entry.Provider,-10}{entry.ItemsPerSecond,8:0.0}");
        }

        return report.Entries.Count == 0 ? 2 : 0;
    }

    /// <summary>
    /// The app is a Windows GUI program, so it has no console of its own: attach to the one that started it, so
    /// <c>--benchmark</c> can print.
    /// </summary>
    private const int StdOutputHandle = -11;

    private static void AttachParentConsole()
    {
        // Redirected output (a pipe or a file) already has a handle; attaching would replace it with the console.
        if (NativeMethods.GetStdHandle(StdOutputHandle) == 0 && NativeMethods.AttachConsole(uint.MaxValue))
        {
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
        }
    }

    /// <summary>
    /// Avalonia configuration used by the XAML designer.
    /// </summary>
    /// <returns>The configured app builder.</returns>
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont();

    /// <summary>
    /// The folder given with <c>--data-dir &lt;folder&gt;</c>, used for the app's data (settings, logs, cache, models) instead of
    /// <c>%LOCALAPPDATA%\MediaFileClassifier</c>, so a published build can run on a throwaway folder (MFC-1024).
    /// </summary>
    internal static string? DataDirectoryArgument(string[] args)
    {
        var index = Array.IndexOf(args, "--data-dir");
        return index >= 0 && index + 1 < args.Length ? Path.GetFullPath(args[index + 1]) : null;
    }

    private static AppBuilder BuildAvaloniaApp(IServiceProvider services)
        => AppBuilder.Configure(() => new App(services))
            .UsePlatformDetect()
            .WithInterFont();

    /// <summary>
    /// The updater (E19-S05): Velopack and GitHub Releases, or with <c>--simulate-update</c> in a Debug build a fake
    /// one that offers a release, so the update UI can be tried without an installed build.
    /// </summary>
    private static MediaFileClassifier.Infrastructure.Abstractions.Updates.IAppUpdater CreateUpdater(string[] args, IServiceProvider provider)
    {
#if DEBUG
        if (args.Contains("--simulate-update"))
        {
            return new Updates.SimulatedAppUpdater(AppVersion.Current.Version);
        }
#endif
        return new Updates.VelopackAppUpdater(AppVersion.Current.Version, provider.GetRequiredService<ILogger<Updates.VelopackAppUpdater>>());
    }

    // The UI smoke tool (MFC-1006) implements these in Debug builds only, in Smoke/Program.Smoke.cs.
    static partial void StartSmoke(string[] args, ref AppPaths appPaths, ref int? exitCode);

    static partial void AddSmokeServices(IServiceCollection services);

    static partial void AddSmokeLogSink(LoggerConfiguration configuration);

    static partial void AttachSmoke(IClassicDesktopStyleApplicationLifetime lifetime, IServiceProvider services);

    static partial void FinishSmoke();

    /// <summary>
    /// With <c>--simulate-crash</c> in a Debug build, throws on the UI thread once the window is up, to check that
    /// unhandled exceptions are logged and don't close the app (E01-S01-T05), and then on a background thread, which
    /// ends the process as a real crash does, so the next start offers a crash report (E19-S08-T01).
    /// </summary>
    private static void SimulateCrashIfRequested(IClassicDesktopStyleApplicationLifetime lifetime, string[] args)
    {
#if DEBUG
        if (args.Contains("--simulate-crash"))
        {
            lifetime.Startup += (_, _) =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(
                    () => throw new InvalidOperationException("Simulated crash (--simulate-crash)."),
                    Avalonia.Threading.DispatcherPriority.Background);
                Avalonia.Threading.Dispatcher.UIThread.Post(
                    () => new Thread(() => throw new InvalidOperationException("Simulated fatal crash (--simulate-crash).")).Start(),
                    Avalonia.Threading.DispatcherPriority.ApplicationIdle);
            };
        }
#endif
    }
}
