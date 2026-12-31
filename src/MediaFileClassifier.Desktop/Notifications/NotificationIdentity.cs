using Velopack.Locators;

namespace MediaFileClassifier.Desktop.Notifications;

/// <summary>
/// How Windows knows the app when it shows its notifications and starts it for a click (D1351, D1352): an app ID and a
/// COM class, both on a Start menu shortcut.
/// </summary>
/// <param name="AppId">The app ID.</param>
/// <param name="ClassId">The COM class that Windows calls for a click.</param>
/// <param name="ShortcutName">The Start menu shortcut's name, which Windows shows as the app's name.</param>
/// <param name="LaunchArguments">The arguments the app is started with for a click. Windows adds <c>-Embedding</c>.</param>
internal sealed record NotificationIdentity(string AppId, Guid ClassId, string ShortcutName, string LaunchArguments)
{
    /// <summary>
    /// The argument of a start for a click.
    /// </summary>
    public const string ClickArgument = "--notification-activated";

    /// <summary>
    /// The Debug-only switch that uses the test identity (D1352).
    /// </summary>
    public const string TestSwitch = "--windows-notifications";

    // Never change them: notifications that are still in the notification centre refer to them.
    private static readonly Guid InstalledClassId = new("5E0B7C52-7B0E-4C0B-9B0F-5B3C2B1C9A61");
    private static readonly Guid TestClassId = new("B7A1D0A4-3C5E-4F64-8B59-0D6E7B6F2C1D");

    /// <summary>
    /// Gets the identity for trying notifications without installing the app.
    /// </summary>
    public static NotificationIdentity Test { get; } = new(
        "MediaFileClassifier.App.Dev", TestClassId, "Media File Classifier (dev)", $"{ClickArgument} {TestSwitch}");

    /// <summary>
    /// The installed app's identity: the app ID is the one that Velopack gives the process and the installer's shortcut.
    /// </summary>
    /// <param name="locator">Finds the installation.</param>
    /// <returns>The identity, or <see langword="null"/> when this copy isn't installed or is the portable one.</returns>
    public static NotificationIdentity? Installed(IVelopackLocator locator) =>
        locator is { CurrentlyInstalledVersion: not null, IsPortable: false, AppUserModelId: { Length: > 0 } appId }
            ? new(appId, InstalledClassId, "Media File Classifier", ClickArgument)
            : null;
}
