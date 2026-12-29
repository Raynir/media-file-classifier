using MediaFileClassifier.Infrastructure.Abstractions.LibraryBackups;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Libraries.BackUpLibrary;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryBackups;

/// <summary>
/// Two apps, each with its own services, back up their own copy of a library at the same time (MFC-1234): the copies have
/// one library ID, as every test library made from the template has.
/// </summary>
public sealed class BackUpSideBySideTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BackUp_OfTheSameLibraryId_IsRefusedInTheSameApp_ButNotInAnother()
    {
        await using var first = await RestoreTestBed.CreateAsync();
        await using var second = await RestoreTestBed.CreateAsync();
        Assert.Equal(first.Session.Current!.Library.Id, second.Session.Current!.Library.Id);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();

        var held = first.SendAsync(
            new BackUpLibraryCommand(first.Temporary.Combine("held"), Progress: new Holding(() =>
            {
                started.TrySetResult();
                release.Wait(TestWait.DefaultTimeout);
            })),
            Token);
        try
        {
            // A backup that ends before it gets to the gate has failed, and the test says how.
            await Task.WhenAny(started.Task, held).WaitAsync(TestWait.Scale(TestWait.DefaultTimeout), Token);
            if (!started.Task.IsCompleted)
            {
                Assert.Fail($"The backup ended before it got to its gate: {(await held).Failure}");
            }

            var again = await first.SendAsync(new BackUpLibraryCommand(first.Temporary.Combine("again")), Token);
            var other = await second.SendAsync(new BackUpLibraryCommand(second.Temporary.Combine("other")), Token);

            Assert.Equal(BackUpLibraryFailure.AlreadyRunning, again.Failure);
            Assert.Null(other.Failure);
            Assert.True(File.Exists(other.Backup!.Path));
        }
        finally
        {
            release.Set();
        }

        Assert.Null((await held).Failure);
    }

    // Not Progress<T>, which reports later and on another thread.
    private sealed class Holding(Action report) : IProgress<LibraryBackupProgress>
    {
        public void Report(LibraryBackupProgress value) => report();
    }
}
