using System.Diagnostics;
using MediaFileClassifier.Desktop.Updates;
using MediaFileClassifier.Testing.Files;

namespace MediaFileClassifier.Desktop.Tests.Updates;

/// <summary>
/// Runs copies of a small Windows program from temporary folders, as stand-ins for the installed app.
/// </summary>
public sealed class WindowsRunningAppCopiesTests : IDisposable
{
    private readonly TemporaryFolder folder = new();
    private readonly List<Process> started = [];

    public void Dispose()
    {
        foreach (var process in started)
        {
            Stop(process);
            process.Dispose();
        }

        folder.Dispose();
    }

    [Fact]
    public void IsAnotherRunning_FindsACopyOfTheSameProgramFile_UntilItEnds()
    {
        var program = Install("app");
        var first = Run(program);
        var copies = new WindowsRunningAppCopies(first.Id);
        Assert.False(copies.IsAnotherRunning());

        var second = Run(program);
        Assert.True(copies.IsAnotherRunning());

        Stop(second);
        Assert.False(copies.IsAnotherRunning());
    }

    [Fact]
    public void IsAnotherRunning_IgnoresTheSameProgramInAnotherFolder()
    {
        var first = Run(Install("app"));
        Run(Install("portable"));

        Assert.False(new WindowsRunningAppCopies(first.Id).IsAnotherRunning());
    }

    [Fact]
    public void IsAnotherRunning_ForAProcessThatIsGone_IsFalse()
    {
        var process = Run(Install("app"));
        Stop(process);

        Assert.False(new WindowsRunningAppCopies(process.Id).IsAnotherRunning());
    }

    private static void Stop(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill();
        }

        process.WaitForExit();
    }

    private string Install(string name)
    {
        var target = Path.Combine(Directory.CreateDirectory(folder.Combine(name)).FullName, "mfc-stand-in.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), target);
        return target;
    }

    private Process Run(string program)
    {
        // Runs far longer than the test, which stops it.
        var process = Process.Start(new ProcessStartInfo(program, "-n 600 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        started.Add(process);
        return process;
    }
}
