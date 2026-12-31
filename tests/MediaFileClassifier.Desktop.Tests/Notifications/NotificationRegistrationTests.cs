using MediaFileClassifier.Desktop.Notifications;
using MediaFileClassifier.Testing.Files;
using Microsoft.Win32;

namespace MediaFileClassifier.Desktop.Tests.Notifications;

/// <summary>
/// Tests for how the app tells Windows to start it for a click, with real shortcuts in a temp folder and a registry key of the test's own.
/// </summary>
public sealed class NotificationRegistrationTests : IDisposable
{
    private const string Executable = @"C:\Windows\System32\notepad.exe";
    private static readonly NotificationIdentity Identity = new("MediaFileClassifier.Tests", Guid.NewGuid(), "Media File Classifier", "--notification-activated");

    private readonly TemporaryFolder folder = new();
    private readonly string classes = @"Software\MediaFileClassifier.Tests\" + Guid.NewGuid().ToString("N");

    private string Shortcut => Path.Combine(folder.Path, "Media File Classifier.lnk");

    private NotificationRegistration Registration => new(Identity, folder.Path, classes);

    [Fact]
    public void InstallersShortcut_GetsTheClass_AndTheCommandIsWritten()
    {
        // The installer's has the app ID and no class (MFC-1243).
        ShellShortcut.Write(Shortcut, Identity.AppId, Guid.Empty, Executable);

        Assert.True(Registration.Register(Executable, createShortcut: false));

        Assert.Equal((Identity.AppId, Identity.ClassId), ShellShortcut.Read(Shortcut));
        Assert.Equal($"\"{Executable}\" --notification-activated", Command());
        Assert.Single(Directory.GetFiles(folder.Path));
    }

    [Fact]
    public void SecondStart_ChangesNothing_AndAMovedAppIsCorrected()
    {
        Registration.Register(Executable, createShortcut: true);
        var written = File.GetLastWriteTimeUtc(Shortcut);

        Registration.Register(@"D:\Elsewhere\App.exe", createShortcut: true);

        Assert.Equal(written, File.GetLastWriteTimeUtc(Shortcut));
        Assert.Equal("\"D:\\Elsewhere\\App.exe\" --notification-activated", Command());
    }

    [Fact]
    public void RenamedShortcut_IsFound_AndABrokenOneIsSkipped()
    {
        var renamed = Path.Combine(Directory.CreateDirectory(Path.Combine(folder.Path, "Photos")).FullName, "MFC.lnk");
        ShellShortcut.Write(renamed, Identity.AppId, Guid.Empty, Executable);
        File.WriteAllText(Path.Combine(folder.Path, "Broken.lnk"), "Not a shortcut.");

        Assert.True(Registration.Register(Executable, createShortcut: false));

        Assert.Equal(Identity.ClassId, ShellShortcut.Read(renamed).ClassId);
    }

    [Fact]
    public void NoShortcut_IsReported_AndNotMade()
    {
        Assert.False(Registration.Register(Executable, createShortcut: false));

        Assert.Empty(Directory.GetFiles(folder.Path));
    }

    [Fact]
    public void Remove_TakesTheClassAway_AndTheShortcutOnlyWhenAsked()
    {
        Registration.Register(Executable, createShortcut: true);

        Registration.Remove(removeShortcut: false);
        Assert.Null(Command());
        Assert.True(File.Exists(Shortcut));

        Registration.Remove(removeShortcut: true);
        Assert.False(File.Exists(Shortcut));
    }

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(classes, throwOnMissingSubKey: false);
        folder.Dispose();
    }

    private string? Command()
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{classes}\{Identity.ClassId:B}\LocalServer32");
        return key?.GetValue(null) as string;
    }
}
