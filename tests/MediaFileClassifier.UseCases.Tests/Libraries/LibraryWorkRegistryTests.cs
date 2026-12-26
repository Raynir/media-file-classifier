using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;

namespace MediaFileClassifier.UseCases.Tests.Libraries;

/// <summary>
/// Tests for <see cref="LibraryWorkRegistry"/> (E02-S08-T02).
/// </summary>
public sealed class LibraryWorkRegistryTests : IAsyncDisposable
{
    private readonly LibraryWorkRegistry registry = new();
    private readonly FakeOpenLibrary library = new(LibraryLayout.FromDirectory(@"D:\Family.mfc"), "Family");
    private readonly FakeOpenLibrary other = new(LibraryLayout.FromDirectory(@"D:\Work.mfc"), "Work");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void GetRunning_ListsEachKindOnce_OfThisLibraryOnly()
    {
        using var backup = registry.Begin(library, LibraryWorkKind.Backup, Token);
        using var first = registry.Begin(library, LibraryWorkKind.BulkAction, Token);
        using var second = registry.Begin(library, LibraryWorkKind.BulkAction, Token);
        using var elsewhere = registry.Begin(other, LibraryWorkKind.MetadataExport, Token);

        Assert.Equal([LibraryWorkKind.BulkAction, LibraryWorkKind.Backup], registry.GetRunning(library));
        first.Dispose();
        second.Dispose();
        backup.Dispose();
        Assert.Empty(registry.GetRunning(library));
    }

    [Fact]
    public async Task Stop_CancelsTheWork_AndWaitsUntilItEnded()
    {
        using var work = registry.Begin(library, LibraryWorkKind.Backup, Token);
        using var elsewhere = registry.Begin(other, LibraryWorkKind.Backup, Token);

        var stopping = registry.StopAsync(library);

        Assert.False(stopping.IsCompleted);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TestWait.NeverAsync(work.Token));
        Assert.False(elsewhere.Token.IsCancellationRequested);
        work.Dispose();
        using var stopped = await stopping;
    }

    [Fact]
    public async Task Begin_WhileTheLibraryCloses_IsStoppedAtOnce()
    {
        var closing = await registry.StopAsync(library);
        using (var late = registry.Begin(library, LibraryWorkKind.Backup, Token))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TestWait.NeverAsync(late.Token));
        }

        closing.Dispose();
        using var after = registry.Begin(library, LibraryWorkKind.Backup, Token);

        Assert.False(after.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task Begin_TheCallersToken_StopsTheWorkToo()
    {
        using var caller = new CancellationTokenSource();
        using var work = registry.Begin(library, LibraryWorkKind.Backup, caller.Token);

        await caller.CancelAsync();

        Assert.True(work.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task ReopeningUndo_ClosingDoesNotWaitForIt_ButQuittingDoes()
    {
        var undo = registry.TryBeginReopeningUndo();

        // It closes the library itself: waiting for it here would wait for itself.
        using (await registry.StopAsync(library).WaitAsync(TestWait.DefaultTimeout, Token))
        {
        }

        Assert.True(registry.HasRunningUndo);
        var finishing = registry.FinishUndosAsync();
        Assert.False(finishing.IsCompleted);
        undo!.Dispose();
        await finishing.WaitAsync(TestWait.DefaultTimeout, Token);
        Assert.False(registry.HasRunningUndo);
    }

    [Fact]
    public async Task TryBeginReopeningUndo_WhileQuitting_Refuses()
    {
        await registry.FinishUndosAsync();

        Assert.Null(registry.TryBeginReopeningUndo());
    }

    public async ValueTask DisposeAsync()
    {
        await library.DisposeAsync();
        await other.DisposeAsync();
    }
}
