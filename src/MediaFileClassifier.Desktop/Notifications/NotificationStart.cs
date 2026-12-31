#if DEBUG
using MediaFileClassifier.Infrastructure.Abstractions.Notifications;
using MediaFileClassifier.Infrastructure.Paths;
#endif
using Velopack.Locators;

namespace MediaFileClassifier.Desktop.Notifications;

/// <summary>
/// The part of a start that has to do with Windows notifications: which identity the app has, and the click it was
/// started for. Every click starts the program, also while a copy runs; the click is then handed to that copy.
/// </summary>
/// <param name="Identity">How Windows knows this copy, or <see langword="null"/> when it isn't installed.</param>
/// <param name="Launch">The click, or <see langword="null"/> for any other start.</param>
/// <param name="Arguments">The arguments for the rest of the start.</param>
/// <param name="ExitCode">Set when the process has nothing left to do.</param>
internal sealed record NotificationStart(NotificationIdentity? Identity, NotificationLaunch? Launch, string[] Arguments, int? ExitCode = null)
{
    private const string EmbeddingArgument = "-Embedding";

    // Windows makes its call right after the start. Without one there is nothing to do, and no window appears by itself.
    private static readonly TimeSpan ClickTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets what keeps the right to come to the front, for a start by a click.
    /// </summary>
    public ForegroundHolder? Foreground { get; init; }

    /// <summary>
    /// Reads the start.
    /// </summary>
    /// <param name="args">The process's arguments.</param>
    /// <returns>What it is.</returns>
    public static NotificationStart Read(string[] args)
    {
        var identity = NotificationIdentity.Installed(VelopackLocator.Current);
#if DEBUG
        if (RunTestSwitch(args) is { } exitCode)
        {
            return new(null, null, args, exitCode);
        }

        if (args.Contains(NotificationIdentity.TestSwitch))
        {
            identity = NotificationIdentity.Test;
        }
#endif
        var start = Read(args, identity, classId => NotificationActivator.WaitForClick(classId, ClickTimeout));
        return start.Launch is null ? start : start with { Foreground = new ForegroundHolder() };
    }

    /// <summary>
    /// Reads the start.
    /// </summary>
    /// <param name="args">The process's arguments.</param>
    /// <param name="identity">The app's identity.</param>
    /// <param name="waitForClick">Waits for the clicked text.</param>
    /// <returns>What it is.</returns>
    internal static NotificationStart Read(string[] args, NotificationIdentity? identity, Func<Guid, string?> waitForClick)
    {
        if (!args.Contains(NotificationIdentity.ClickArgument))
        {
            return new(identity, null, args);
        }

        if (identity is null || waitForClick(identity.ClassId) is not { } clicked)
        {
            return new(identity, null, args, ExitCode: 0);
        }

        var launch = NotificationLaunch.Parse(clicked);
        string[] rest = [.. args.Where(arg => arg != NotificationIdentity.ClickArgument && !arg.Equals(EmbeddingArgument, StringComparison.OrdinalIgnoreCase))];
        return new(identity, launch, launch.Data is { } data ? [.. rest, "--data-dir", data] : rest);
    }

    /// <summary>
    /// For the uninstaller: takes the notifications and the registration away.
    /// </summary>
    public static void RemoveInstalled()
    {
        if (NotificationIdentity.Installed(VelopackLocator.Current) is { } identity)
        {
            new NotificationRegistration(identity).Remove(removeShortcut: false);
        }
    }

#if DEBUG
    /// <summary>
    /// <c>--windows-notifications test</c> sends a sample notification (with <c>--data-dir</c>, a click opens that folder), and <c>--windows-notifications remove</c> removes the
    /// test identity. Alone, the switch lets the app send its own (D1352), and with <c>demo</c> it makes some up (<see cref="NotificationDemo"/>).
    /// </summary>
    private static int? RunTestSwitch(string[] args)
    {
        var index = Array.IndexOf(args, NotificationIdentity.TestSwitch);
        var command = index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        var registration = new NotificationRegistration(NotificationIdentity.Test);
        switch (command)
        {
            case "remove":
                registration.Remove(removeShortcut: true);
                return 0;
            case "test":
                registration.Register(Environment.ProcessPath!, createShortcut: true);

                // Windows shows nothing for a shortcut it has only just seen (MFC-1243).
                Task.Delay(TimeSpan.FromSeconds(8), TimeProvider.System).GetAwaiter().GetResult();
                using (var notifications = new WindowsNotifications(
                    Program.DataDirectoryArgument(args) is { } data ? new AppPaths(data) : new AppPaths(),
                    new NotificationStart(NotificationIdentity.Test, null, args),
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<WindowsNotifications>.Instance))
                {
                    var shown = notifications.Show(new SystemNotification("test", "Import finished")
                    {
                        Details = "1,204 imported, 12 failed",
                        LibraryName = "Family photos",
                        Buttons = ["View failed items"],
                    });
                    return shown ? 0 : 1;
                }

            default:
                return null;
        }
    }
#endif
}
