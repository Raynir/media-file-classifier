using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.UI.Notifications;

namespace MediaFileClassifier.Desktop.Notifications;

/// <summary>
/// Tells Windows, for this user only, how to start the app for a clicked notification (D1351): the COM class in the registry
/// and on the Start menu shortcut. Checked at every start, so it repairs itself, and removed by the uninstaller.
/// </summary>
/// <param name="identity">The app's identity.</param>
/// <param name="shortcuts">The Start menu's programs folder; tests give another.</param>
/// <param name="classes">The registry key of the user's COM classes, below <c>HKCU</c>; tests give another.</param>
internal sealed class NotificationRegistration(NotificationIdentity identity, string? shortcuts = null, string classes = @"Software\Classes\CLSID")
{
    private readonly string shortcuts = shortcuts ?? Environment.GetFolderPath(Environment.SpecialFolder.Programs);

    private string ClassKey => $@"{classes}\{identity.ClassId:B}";

    /// <summary>
    /// Registers the app where it isn't registered yet.
    /// </summary>
    /// <param name="executable">The app's program file.</param>
    /// <param name="createShortcut">Whether to make a missing shortcut. The installer makes the installed app's.</param>
    /// <returns><see langword="false"/> when there is no shortcut, so Windows shows no notifications.</returns>
    public bool Register(string executable, bool createShortcut)
    {
        var command = $"\"{executable}\" {identity.LaunchArguments}";
        using (var key = Registry.CurrentUser.CreateSubKey($@"{ClassKey}\LocalServer32"))
        {
            if (key.GetValue(null) as string != command)
            {
                key.SetValue(null, command);
            }
        }

        if (FindShortcut() is { } shortcut)
        {
            if (ShellShortcut.Read(shortcut) != (identity.AppId, identity.ClassId))
            {
                ShellShortcut.Write(shortcut, identity.AppId, identity.ClassId);
            }

            return true;
        }

        if (createShortcut)
        {
            ShellShortcut.Write(DefaultShortcut(), identity.AppId, identity.ClassId, executable);
        }

        return createShortcut;
    }

    /// <summary>
    /// Removes the registration and the app's notifications. What can't be removed is left: an uninstaller can't ask.
    /// </summary>
    /// <param name="removeShortcut">Whether to delete the shortcut too. The uninstaller deletes the installed app's.</param>
    public void Remove(bool removeShortcut)
    {
        Try(() => ToastNotificationManager.History.Clear(identity.AppId));
        Try(() => Registry.CurrentUser.DeleteSubKeyTree(ClassKey, throwOnMissingSubKey: false));
        if (removeShortcut)
        {
            Try(() => File.Delete(DefaultShortcut()));
        }
    }

    /// <summary>
    /// Whether an exception is one that Windows, the registry or the file system gives, and not a mistake of ours.
    /// </summary>
    /// <param name="exception">The exception.</param>
    /// <returns><see langword="true"/> to go on without what failed.</returns>
    internal static bool IsExpected(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or ExternalException or InvalidCastException;

    private static void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            // Nothing to do about it.
        }
    }

    private string DefaultShortcut() => Path.Combine(shortcuts, identity.ShortcutName + ".lnk");

    // The user can move or rename the shortcut within the Start menu.
    private string? FindShortcut()
    {
        if (File.Exists(DefaultShortcut()))
        {
            return DefaultShortcut();
        }

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        return Directory.Exists(shortcuts) ? Directory.EnumerateFiles(shortcuts, "*.lnk", options).FirstOrDefault(HasAppId) : null;
    }

    private bool HasAppId(string path)
    {
        try
        {
            return ShellShortcut.Read(path).AppId == identity.AppId;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            return false;
        }
    }
}
