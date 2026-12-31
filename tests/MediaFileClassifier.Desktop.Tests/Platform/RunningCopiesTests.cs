using System.Collections.Concurrent;
using System.IO.Pipes;
using MediaFileClassifier.Desktop.Notifications;
using MediaFileClassifier.Desktop.Platform;
using MediaFileClassifier.Infrastructure.Paths;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Shell.Tray;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Desktop.Tests.Platform;

/// <summary>
/// Tests for how a second start finds and asks the running copies (D1341), over real named pipes. Each test has its own
/// data folder name, so tests don't hear each other.
/// </summary>
public sealed class RunningCopiesTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "mfc-copies-" + Guid.NewGuid().ToString("N"));
    private readonly List<CopyRequestServer> servers = [];
    private int nextProcess = 900_000_000;

    [Fact]
    public async Task HiddenCopy_IsShown_AndTheStartEnds()
    {
        var copy = Copy(hiddenSince: 5);

        Assert.True(await StartAsync(folder));

        Assert.Equal(1, copy.Shown);
    }

    [Fact]
    public async Task VisibleCopy_IsLeftAlone_AndTheStartGoesOn()
    {
        var copy = Copy(hiddenSince: null);

        Assert.False(await StartAsync(folder));

        Assert.Equal(0, copy.Shown);
    }

    [Fact]
    public async Task NoCopy_TheStartGoesOn() => Assert.False(await StartAsync(folder));

    [Fact]
    public async Task SeveralCopies_TheOneHiddenLastIsShown_ThenTheNext()
    {
        var first = Copy(hiddenSince: 5);
        var last = Copy(hiddenSince: 9);
        var visible = Copy(hiddenSince: null);

        Assert.True(await StartAsync(folder));
        Assert.Equal((0, 1, 0), (first.Shown, last.Shown, visible.Shown));

        Assert.True(await StartAsync(folder));
        Assert.Equal((1, 1, 0), (first.Shown, last.Shown, visible.Shown));

        Assert.False(await StartAsync(folder));
    }

    [Fact]
    public async Task AnotherDataFolder_IsNotSeen_ButAnotherSpellingIs()
    {
        var copy = Copy(hiddenSince: 5);

        Assert.False(await StartAsync(folder + "2"));
        Assert.True(await StartAsync(folder.ToUpperInvariant() + Path.DirectorySeparatorChar));

        Assert.Equal(1, copy.Shown);
    }

    [Fact]
    public async Task CopyThatDoesNotAnswer_IsGivenUpOn()
    {
        await using var silent = new NamedPipeServerStream(
            RunningCopies.PipeName(folder, nextProcess), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        Assert.False(await Task.Run(() => RunningCopies.TryShowHiddenWindow(folder, TimeSpan.FromMilliseconds(200))));
    }

    [Theory]
    [InlineData(true, @"D:\Library", "second here")]
    [InlineData(false, @"D:\Library", "first any")]
    [InlineData(true, null, "first any")]
    public async Task Click_GoesToTheCopyWithItsLibrary_ElseToAny(bool isLibraryOpen, string? library, string expected)
    {
        var taken = new ConcurrentQueue<string>();
        var launch = new NotificationLaunch(Guid.NewGuid(), library, 1, Data: null);
        Listen(Taker("first any", OpenNotificationRequest.RequestName), new Handler(OpenNotificationHereRequest.RequestName, _ => null));
        Listen(new Handler(OpenNotificationRequest.RequestName, _ => null), isLibraryOpen
            ? Taker("second here", OpenNotificationHereRequest.RequestName)
            : new Handler(OpenNotificationHereRequest.RequestName, _ => null));

        Assert.True(await OpenAsync(launch));

        Assert.Equal([expected], taken);

        Handler Taker(string name, string request) => new(request, argument =>
        {
            Assert.Equal(launch, NotificationLaunch.Parse(argument));
            taken.Enqueue(name);
            return "opened";
        });
    }

    [Fact]
    public async Task Click_ThatNoCopyTakes_IsLeftToThisProcess()
    {
        var launch = new NotificationLaunch(null, @"D:\Library", null, Data: null);
        Assert.False(await OpenAsync(launch));

        Copy(hiddenSince: null);

        Assert.False(await OpenAsync(launch));
    }

    [Fact]
    public async Task SecondClick_WaitsForTheCopyThatIsStarting()
    {
        using var first = RunningCopies.AnnounceStart(folder, out var isSecondStart);
        using var second = RunningCopies.AnnounceStart(folder, out var isFirstStarting);
        Assert.Equal((false, true), (isSecondStart, isFirstStarting));
        var click = Task.Run(() => RunningCopies.TryOpenNotification(
            folder, new NotificationLaunch(null, null, null, Data: null), second, TestWait.DefaultTimeout));

        Listen(new Handler(OpenNotificationRequest.RequestName, _ => "opened"));
        first!.Set();

        Assert.True(await click);
    }

    [Fact]
    public async Task Request_CarriesItsArgument_AndAnUnknownOneIsDeclined()
    {
        var pipe = RunningCopies.PipeName(folder, nextProcess);
        Listen(new Handler("echo", argument => argument + "!"), new Handler("fails", _ => throw new InvalidOperationException("Broken.")));

        Assert.Equal("a\tb\nc é!", await Task.Run(() => RunningCopies.Ask(pipe, "echo", "a\tb\nc é", TestWait.DefaultTimeout)));
        Assert.Null(await Task.Run(() => RunningCopies.Ask(pipe, "newer-request", null, TestWait.DefaultTimeout)));
        Assert.Null(await Task.Run(() => RunningCopies.Ask(pipe, "fails", null, TestWait.DefaultTimeout)));

        // It still listens after a failure.
        Assert.Equal("x!", await Task.Run(() => RunningCopies.Ask(pipe, "echo", "x", TestWait.DefaultTimeout)));
    }

    [Fact]
    public async Task Request_ThatWaitedTooLongForTheUiThread_IsNotHandledAnymore()
    {
        var asked = false;
        var handled = false;
        var clock = new ManualClock();
        var server = new CopyRequestServer(new AppPaths(folder), [new Handler("show", _ => (handled = true).ToString())], NullLogger<CopyRequestServer>.Instance);
        servers.Add(server);
        var pipe = RunningCopies.PipeName(folder, nextProcess++);
        server.Start(
            pipe,
            work =>
            {
                // The UI thread is busy for longer than the request may take.
                asked = true;
                clock.Advance(TimeSpan.FromSeconds(6));
                return Task.FromResult(work());
            },
            clock);

        Assert.Null(await Task.Run(() => RunningCopies.Ask(pipe, "show", null, TestWait.DefaultTimeout)));

        Assert.True(asked);
        Assert.False(handled);
    }

    public void Dispose() => servers.ForEach(server => server.Dispose());

    private static Task<bool> StartAsync(string dataDirectory) =>
        Task.Run(() => RunningCopies.TryShowHiddenWindow(dataDirectory, TestWait.DefaultTimeout));

    private Task<bool> OpenAsync(NotificationLaunch launch) =>
        Task.Run(() => RunningCopies.TryOpenNotification(folder, launch, timeout: TestWait.DefaultTimeout));

    private FakeCopy Copy(long? hiddenSince)
    {
        var copy = new FakeCopy { HiddenSince = hiddenSince };
        Listen(
            new Handler(HiddenSinceRequest.RequestName, _ => copy.HiddenSince?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new Handler(ShowHiddenWindowRequest.RequestName, _ => copy.Show()));
        return copy;
    }

    private void Listen(params ICopyRequestHandler[] handlers)
    {
        var server = new CopyRequestServer(new AppPaths(folder), handlers, NullLogger<CopyRequestServer>.Instance);
        servers.Add(server);
        server.Start(RunningCopies.PipeName(folder, nextProcess++), work => Task.Run(work));
    }

    private sealed class FakeCopy
    {
        public long? HiddenSince { get; set; }

        public int Shown { get; private set; }

        public string? Show()
        {
            if (HiddenSince is null)
            {
                return null;
            }

            HiddenSince = null;
            Shown++;
            return "shown";
        }
    }

    private sealed class Handler(string name, Func<string?, string?> answer) : ICopyRequestHandler
    {
        public string Name => name;

        public string? Handle(string? argument) => answer(argument);
    }
}
