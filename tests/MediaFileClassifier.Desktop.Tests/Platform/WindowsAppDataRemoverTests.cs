using System.Diagnostics;
using MediaFileClassifier.Desktop.Platform;
using MediaFileClassifier.Infrastructure.Abstractions.Paths;
using MediaFileClassifier.Infrastructure.Paths;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Timing;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Desktop.Tests.Platform;

/// <summary>
/// Tests of <see cref="WindowsAppDataRemover"/> (MFC-865, D832): which folders it refuses to delete, that a library
/// inside refuses the removal, and the helper it starts at exit. No helper is started: the start is recorded.
/// </summary>
public sealed class WindowsAppDataRemoverTests : IDisposable
{
    private const string LocalAppData = @"C:\Users\Test\AppData\Local";
    private const string Profile = @"C:\Users\Test";
    private const string AppFolder = @"C:\Users\Test\AppData\Local\Programs\MediaFileClassifier.App\current";

    private static readonly SystemFolders Folders = new(
        LocalAppData,
        @"C:\Windows\System32",
        [Profile, LocalAppData, @"C:\Users\Test\AppData\Roaming", @"C:\Users\Test\Documents", @"C:\Windows", @"C:\Program Files", AppFolder]);

    private readonly TemporaryFolder temp = new();
    private readonly List<ProcessStartInfo> started = [];

    public void Dispose() => temp.Dispose();

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"relative\MediaFileClassifier")]
    [InlineData(@"C:MediaFileClassifier")]
    [InlineData(@"C:\")]
    [InlineData(@"D:\")]
    [InlineData(@"\\server\share")]
    [InlineData(Profile)]
    [InlineData(@"C:\Users\Test\")]
    [InlineData(@"C:\Users")]
    [InlineData(LocalAppData)]
    [InlineData(@"C:\Users\Test\AppData")]
    [InlineData(@"C:\Users\Test\Documents")]
    [InlineData(@"C:\Windows")]
    [InlineData(@"C:\Users\Test\AppData\Local\Programs")]
    public void CheckFolder_RefusesEmptyRootsAndSystemFolders_EvenWhenChosen(string folder)
    {
        Assert.Null(WindowsAppDataRemover.CheckFolder(folder, isOverride: true, Folders));
        Assert.Null(WindowsAppDataRemover.CheckFolder(folder, isOverride: false, Folders));
    }

    [Theory]
    [InlineData(@"C:\Users\Test\AppData\Local\Other")]
    [InlineData(@"D:\Throwaway\MediaFileClassifier")]
    [InlineData(@"C:\Users\Test\AppData\Roaming\MediaFileClassifier")]
    public void CheckFolder_WithoutDataDir_RefusesAnythingButTheDefaultFolder(string folder)
    {
        Assert.Null(WindowsAppDataRemover.CheckFolder(folder, isOverride: false, Folders));
    }

    [Theory]
    [InlineData(@"C:\Users\Test\AppData\Local\MediaFileClassifier")]
    [InlineData(@"C:\Users\Test\AppData\Local\MediaFileClassifier\")]
    [InlineData(@"c:\users\test\appdata\local\mediafileclassifier")]
    public void CheckFolder_AcceptsTheDefaultFolder(string folder)
    {
        Assert.Equal(folder.TrimEnd('\\'), WindowsAppDataRemover.CheckFolder(folder, isOverride: false, Folders));
    }

    [Theory]
    [InlineData(@"D:\Throwaway\mfc-data", @"D:\Throwaway\mfc-data")]
    [InlineData(@"D:\Throwaway\mfc-data\", @"D:\Throwaway\mfc-data")]
    [InlineData(@"C:\Users\Test\AppData\Local\Temp\MediaFileClassifier-smoke\run-1", @"C:\Users\Test\AppData\Local\Temp\MediaFileClassifier-smoke\run-1")]
    public void CheckFolder_AcceptsAFolderChosenWithDataDir(string folder, string expected)
    {
        Assert.Equal(expected, WindowsAppDataRemover.CheckFolder(folder, isOverride: true, Folders));
    }

    [Fact]
    public void BuildHelperArguments_WaitsForTheProcess_ThenDeletesTheFolderFromTheVariable_UnlessTheAppRuns()
    {
        var arguments = WindowsAppDataRemover.BuildHelperArguments(4321, "MediaFileClassifier.Desktop.exe");

        const string Tools = "\"%SystemRoot%\\System32\\";
        const string Scan = "set \"MFC_TASKLIST_OK=\" & set \"MFC_PID_SEEN=\" & set \"MFC_APP_SEEN=\""
            + " & (for /f \"tokens=1,2 delims=,\" %a in ('" + Tools + "tasklist.exe\" /fo csv /nh') do @("
            + "(if /i %a==\"tasklist.exe\" set \"MFC_TASKLIST_OK=1\") & (if %b==\"4321\" set \"MFC_PID_SEEN=1\")"
            + " & (if /i %a==\"MediaFileClassifier.Desktop.exe\" set \"MFC_APP_SEEN=1\")))";
        const string Idle = "if defined MFC_TASKLIST_OK if not defined MFC_APP_SEEN";
        const string Delay = Tools + "ping.exe\" -n 2 127.0.0.1 >nul";
        Assert.Equal(
            "/d /q /v:off /e:on /s /c \"set \"MFC_APP_EXITED=\""
            + " & (for /l %i in (1,1,60) do @if not defined MFC_APP_EXITED (" + Scan
            + " & (if defined MFC_TASKLIST_OK if not defined MFC_PID_SEEN set \"MFC_APP_EXITED=1\") & if not defined MFC_APP_EXITED " + Delay + "))"
            + " & if defined MFC_APP_EXITED if defined MFC_REMOVE_APP_DATA (" + Scan + " & " + Idle + " (rd /s /q \"%MFC_REMOVE_APP_DATA%\""
            + " & if exist \"%MFC_REMOVE_APP_DATA%\" (" + Delay + " & " + Delay + " & " + Scan + " & " + Idle + " rd /s /q \"%MFC_REMOVE_APP_DATA%\")))\"",
            arguments);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void BuildHelperArguments_RefusesAnInvalidProcessId(int processId)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowsAppDataRemover.BuildHelperArguments(processId, "app.exe"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("my app.exe")]
    [InlineData("a&b.exe")]
    [InlineData("a\"b.exe")]
    public void BuildHelperArguments_RefusesAnExecutableNameCmdWouldParse(string imageName)
    {
        Assert.ThrowsAny<ArgumentException>(() => WindowsAppDataRemover.BuildHelperArguments(4321, imageName));
    }

    [Fact]
    public void StartScheduledRemoval_StartsAHiddenHelper_WithTheFolderInItsEnvironment()
    {
        var data = DataFolder("100% & ^data");
        var remover = Create(data);

        var check = remover.ScheduleRemovalOnExit([temp.Combine("Family.mfc")]);
        remover.StartScheduledRemoval();

        Assert.Equal(AppDataRemovalStatus.Allowed, check.Status);
        var helper = Assert.Single(started);
        Assert.Equal(@"C:\Windows\System32\cmd.exe", helper.FileName);
        Assert.Equal(WindowsAppDataRemover.BuildHelperArguments(Environment.ProcessId, WindowsAppDataRemover.CurrentImageName), helper.Arguments);
        Assert.Equal(@"C:\Windows\System32", helper.WorkingDirectory);
        Assert.False(helper.UseShellExecute);
        Assert.True(helper.CreateNoWindow);
        Assert.Equal(data, helper.Environment[WindowsAppDataRemover.FolderVariable]);
        Assert.DoesNotContain(data, helper.Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(data));
    }

    [Fact]
    public void StartScheduledRemoval_AfterTheRemovalWasCancelled_StartsNothing()
    {
        var remover = Create(DataFolder("data"));
        remover.ScheduleRemovalOnExit([]);

        remover.CancelScheduledRemoval();
        remover.StartScheduledRemoval();

        Assert.False(remover.IsScheduled);
        Assert.Empty(started);
    }

    [Fact]
    public void StartScheduledRemoval_WhenNotScheduled_StartsNothing()
    {
        var remover = Create(DataFolder("data"));

        remover.StartScheduledRemoval();

        Assert.Empty(started);
        Assert.False(remover.IsScheduled);
    }

    [Fact]
    public void Schedule_WithAKnownLibraryInside_RefusesAndStartsNothing()
    {
        var data = DataFolder("data");
        var library = Path.Combine(data, "libraries", "Family.mfc");
        var remover = Create(data);

        var check = remover.ScheduleRemovalOnExit([temp.Combine("Other.mfc"), library]);
        remover.StartScheduledRemoval();

        Assert.Equal(new AppDataRemovalCheck(AppDataRemovalStatus.LibraryInside, library), check);
        Assert.False(remover.IsScheduled);
        Assert.Empty(started);
    }

    [Fact]
    public void Check_WithALibraryDatabaseInside_Refuses_EvenWhenTheAppDoesNotKnowIt()
    {
        var data = DataFolder("data");
        var library = Path.Combine(data, "old", "Trips.mfc");
        Directory.CreateDirectory(library);
        File.WriteAllText(Path.Combine(library, "library.db"), string.Empty);

        var check = Create(data).Check([]);

        Assert.Equal(new AppDataRemovalCheck(AppDataRemovalStatus.LibraryInside, library), check);
    }

    [Fact]
    public void StartScheduledRemoval_WhenALibraryAppearedAfterScheduling_StartsNothing()
    {
        var data = DataFolder("data");
        var remover = Create(data);
        remover.ScheduleRemovalOnExit([]);
        Directory.CreateDirectory(Path.Combine(data, "New.mfc"));
        File.WriteAllText(Path.Combine(data, "New.mfc", "library.db"), string.Empty);

        remover.StartScheduledRemoval();

        Assert.Empty(started);
    }

    [Fact]
    public void Check_TheDefaultFolderElsewhereWithoutDataDir_IsUnsafe()
    {
        var remover = new WindowsAppDataRemover(
            new AppPaths(DataFolder(AppPaths.AppFolderName)), isOverride: false, NullLogger<WindowsAppDataRemover>.Instance, Folders, started.Add);

        var check = remover.ScheduleRemovalOnExit([]);
        remover.StartScheduledRemoval();

        Assert.Equal(AppDataRemovalStatus.UnsafeFolder, check.Status);
        Assert.Empty(started);
    }

    [Fact]
    public void Check_AFolderThatIsAJunction_IsUnsafe()
    {
        var target = DataFolder("target");
        var link = temp.Combine("link");
        CreateJunction(link, target);

        var check = Create(link).Check([]);

        Assert.Equal(AppDataRemovalStatus.UnsafeFolder, check.Status);
    }

    [Fact]
    public async Task Helper_DeletesTheFolder_OnceTheProcessHasExited()
    {
        var data = DataFolder("100% & ^data (é)");
        Directory.CreateDirectory(Path.Combine(data, "logs"));
        File.WriteAllText(Path.Combine(data, "logs", "mfc-1.log"), "log");
        var sibling = DataFolder("sibling");
        using var blocker = StartBlocker();
        using var helper = StartHelper(blocker.Id, data, maxWaitSeconds: 30, imageName: "mfc-not-running.exe");

        blocker.Kill();
        await TestWait.UntilAsync(() => !Directory.Exists(data), () => $"the helper to delete {data}");
        await helper.WaitForExitAsync(Token);

        Assert.True(Directory.Exists(sibling));
        Assert.True(Directory.Exists(temp.Path));
    }

    [Fact]
    public async Task Helper_WhileTheProcessStillRuns_GivesUpWithoutDeleting()
    {
        var data = DataFolder("data");
        using var blocker = StartBlocker();
        try
        {
            using var helper = StartHelper(blocker.Id, data, maxWaitSeconds: 1, imageName: "mfc-not-running.exe");

            await helper.WaitForExitAsync(Token);

            Assert.True(File.Exists(Path.Combine(data, "settings.json")));
        }
        finally
        {
            blocker.Kill();
        }
    }

    [Fact]
    public async Task Helper_WhenTheAppRunsAgainAfterTheProcessExited_DeletesNothing()
    {
        // The watched process exits, but another process of the same executable (the app started again) still runs.
        var data = DataFolder("data");
        using var exiting = StartBlocker();
        using var restarted = StartBlocker();
        try
        {
            using var helper = StartHelper(exiting.Id, data, maxWaitSeconds: 30, imageName: "PING.EXE");

            exiting.Kill();
            await helper.WaitForExitAsync(Token);

            Assert.True(File.Exists(Path.Combine(data, "settings.json")));
        }
        finally
        {
            restarted.Kill();
        }
    }

    [Fact]
    public async Task Helper_WhenTasklistCannotRun_DeletesNothing()
    {
        // The process has exited, but tasklist can't be found, so nothing shows that it has: fail safe.
        var data = DataFolder("data");
        int exitedId;
        using (var exited = StartBlocker())
        {
            exitedId = exited.Id;
            exited.Kill();
            await exited.WaitForExitAsync(Token);
        }

        using var helper = StartHelper(exitedId, data, maxWaitSeconds: 2, imageName: "mfc-not-running.exe", systemRoot: temp.Combine("no-windows"));
        await helper.WaitForExitAsync(Token);

        Assert.True(File.Exists(Path.Combine(data, "settings.json")));
    }

    [Fact]
    public void Check_WithALibraryDatabaseInsideALinkedFolder_IsAllowed_AsRdDoesNotFollowLinks()
    {
        // The library behind a junction is outside the folder: rd /s removes the junction, not what it points to.
        var data = DataFolder("data");
        var outside = temp.Combine("outside");
        Directory.CreateDirectory(Path.Combine(outside, "Trips.mfc"));
        File.WriteAllText(Path.Combine(outside, "Trips.mfc", "library.db"), string.Empty);
        CreateJunction(Path.Combine(data, "link"), outside);

        var check = Create(data).Check([]);

        Assert.Equal(AppDataRemovalStatus.Allowed, check.Status);
    }

    private static void CreateJunction(string link, string target)
    {
        // A junction needs no privilege, unlike a symbolic link; .NET can't create one, so mklink does.
        using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        mklink.WaitForExit();
        Assert.Equal(0, mklink.ExitCode);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A process that runs until it is killed, standing in for the app.
    private static Process StartBlocker() =>
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 120 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;

    // Starts the real helper as StartScheduledRemoval does, for another process than this one, and in another working
    // folder, so the helper's tools are found by their full paths, not next to it.
    private static Process StartHelper(int processId, string folder, int maxWaitSeconds, string imageName, string? systemRoot = null)
    {
        var startInfo = new ProcessStartInfo(
            Path.Combine(Environment.SystemDirectory, "cmd.exe"), WindowsAppDataRemover.BuildHelperArguments(processId, imageName, maxWaitSeconds))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
        };
        startInfo.Environment[WindowsAppDataRemover.FolderVariable] = folder;
        if (systemRoot is not null)
        {
            startInfo.Environment["SystemRoot"] = systemRoot;
        }

        return Process.Start(startInfo)!;
    }

    private WindowsAppDataRemover Create(string dataDirectory) =>
        new(new AppPaths(dataDirectory), isOverride: true, NullLogger<WindowsAppDataRemover>.Instance, Folders, started.Add);

    private string DataFolder(string name)
    {
        var path = temp.Combine(name);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "settings.json"), "{}");
        return path;
    }
}
