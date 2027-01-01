using Avalonia.Controls;
using MediaFileClassifier.Domain.Duplicates;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Libraries;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Tests.Review;
using MediaFileClassifier.UseCases.Review.ReviewItems;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Shell.Tray;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.UseCases.Duplicates.Resolution.ResolveDuplicateGroup;
using MediaFileClassifier.UseCases.Duplicates.Resolution.UndoDuplicateResolution;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediaFileClassifier.UseCases.Libraries.LeaveLibrary;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Metadata.UndoBulkEdit;
using MediaFileClassifier.UseCases.Review.UndoReviewAction;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Shell;

/// <summary>
/// Closing the main window while an undo runs (MFC-1214): the app waits for it, and says so.
/// </summary>
public sealed class QuitDuringUndoTests : IAsyncDisposable
{
    // More than one batch of the repository, so an undo can be held between two of them.
    private const int Items = 200;

    private readonly TestServices app = TestServices.Build(fullStack: true, configure: services => services.AddSingleton<ITrayIcon>(new FakeTrayIcon()));
    private readonly ManualResetEventSlim gate = new();
    private readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool armed;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ISender Sender => app.Services.GetRequiredService<ISender>();

    private ILibrarySession Session => app.Services.GetRequiredService<ILibrarySession>();

    public enum Undo
    {
        BulkEdit,
        ReviewAction,
        DuplicateResolution,
    }

    [Theory]
    [InlineData(Undo.BulkEdit)]
    [InlineData(Undo.ReviewAction)]
    [InlineData(Undo.DuplicateResolution)]
    public Task Close_DuringAnUndo_ShowsItIsFinishing_AndClosesOnceItIsDone(Undo kind) => TestApp.RunAsync(async () =>
    {
        await ReviewTestLibrary.CreateAsync(app, kind == Undo.DuplicateResolution ? 0 : Items);
        await OpenHeldLibraryAsync();
        var (undo, undone) = await PrepareAsync(kind);
        app.Services.GetRequiredService<ISettingsStore>().SetValue(KnownSettings.CloseWindow, CloseWindowBehavior.Quit);
        var guard = app.Services.GetRequiredService<QuitGuard>();
        var window = new Window();
        var closed = false;
        window.Closed += (_, _) => closed = true;
        guard.Attach(window);
        window.Show();

        armed = true;
        var undoing = Task.Run(undo, Token);
        await reached.Task.WaitAsync(TestWait.DefaultTimeout, Token);
        window.Close();
        window.Close();

        await TestWait.UntilAsync(() => Dialog(window) is not null, () => "the waiting dialog didn't open");
        var dialog = Dialog(window)!;
        dialog.Close();
        Assert.True(dialog.IsVisible);
        Assert.False(closed);
        Assert.False(undoing.IsCompleted);

        // Nothing new starts while the app closes.
        using (var late = app.Services.GetRequiredService<LibraryWorkRegistry>().Begin(Session.Current!, LibraryWorkKind.Undo, Token))
        {
            Assert.True(late.Token.IsCancellationRequested);
        }

        gate.Set();
        await TestWait.UntilAsync(() => closed, () => "the window didn't close");

        // The window waits for the undo's registered work, which ends just before its task does.
        await undoing.WaitAsync(TestWait.Scale(TestWait.DefaultTimeout), Token);
        Assert.True(await undone(), "the undo wasn't finished");
    });

    [Theory]
    [InlineData(CloseAnswer.Quit)]
    [InlineData(CloseAnswer.KeepRunning)]
    [InlineData(CloseAnswer.Cancel)]
    public Task Close_DuringAnUndo_WithAsk_AsksFirst_AndTheUndoIsFinishedWhateverTheAnswer(CloseAnswer answer) => TestApp.RunAsync(async () =>
    {
        await ReviewTestLibrary.CreateAsync(app, Items);
        await OpenHeldLibraryAsync();
        var (undo, undone) = await PrepareAsync(Undo.ReviewAction);
        var window = new Window();
        var closed = false;
        window.Closed += (_, _) => closed = true;
        app.Services.GetRequiredService<QuitGuard>().Attach(window);
        window.Show();
        armed = true;
        var undoing = Task.Run(undo, Token);
        await reached.Task.WaitAsync(TestWait.DefaultTimeout, Token);

        window.Close();
        await TestWait.UntilAsync(() => Question(window) is not null, () => "the question didn't open");

        // Nothing is stopped or waited for before the answer.
        Assert.Contains("An undo is running.", Question(window)!.Message, StringComparison.Ordinal);
        Assert.Null(Dialog(window));
        Assert.False(app.Services.GetRequiredService<LibraryWorkRegistry>().IsQuitting);
        Question(window)!.Answer(answer);

        if (answer == CloseAnswer.Quit)
        {
            await TestWait.UntilAsync(() => Dialog(window) is not null, () => "the waiting dialog didn't open");
        }
        else
        {
            await TestWait.UntilAsync(
                () => window.OwnedWindows.Count == 0 && window.IsVisible == (answer == CloseAnswer.Cancel), () => "the window didn't stay or hide");
        }

        Assert.False(closed);
        Assert.False(undoing.IsCompleted);
        gate.Set();
        await undoing.WaitAsync(TestWait.Scale(TestWait.DefaultTimeout), Token);
        if (answer == CloseAnswer.Quit)
        {
            await TestWait.UntilAsync(() => closed, () => "the window didn't close");
        }

        Assert.Equal(answer == CloseAnswer.Quit, closed);
        Assert.True(await undone(), "the undo wasn't finished");
    });

    [Fact]
    public Task Close_WithAShortUndo_ShowsNoDialog() => TestApp.RunAsync(async () =>
    {
        await Sender.Send(new CreateLibraryCommand("Family", app.Root), Token);
        var registry = app.Services.GetRequiredService<LibraryWorkRegistry>();
        var work = registry.Begin(Session.Current!, LibraryWorkKind.Undo, Token);
        app.Services.GetRequiredService<ISettingsStore>().SetValue(KnownSettings.CloseWindow, CloseWindowBehavior.Quit);
        var window = new Window();
        var closed = false;
        var dialogs = 0;
        window.Closed += (_, _) => closed = true;
        app.Services.GetRequiredService<QuitGuard>().Attach(window);
        window.Show();

        window.Close();
        dialogs = window.OwnedWindows.Count;
        work.Dispose();
        await TestWait.UntilAsync(() => closed, () => "the window didn't close");

        Assert.Equal(0, dialogs);
    });

    public async ValueTask DisposeAsync()
    {
        gate.Set();
        await app.DisposeAsync();
        gate.Dispose();
    }

    private static Window? Dialog(Window owner) => owner.OwnedWindows.FirstOrDefault(window => window.Content is QuitUndoViewModel);

    private static CloseQuestionViewModel? Question(Window owner) =>
        owner.OwnedWindows.Select(window => window.Content).OfType<CloseQuestionViewModel>().FirstOrDefault();

    private async Task OpenHeldLibraryAsync()
    {
        var directory = Session.Current!.Layout.RootDirectory;
        await Sender.Send(new CreateLibraryCommand("Other", app.Root), Token);
        var store = app.Services.GetRequiredService<ILibraryStore>();
        await app.Services.GetRequiredService<LibrarySwitcher>().SwitchAsync(
            directory, async token => HeldLibrary.Wrap(await store.OpenAsync(directory, token), reached, gate, () => armed), Token);
    }

    // Makes something to undo; gives the undo and whether all of it is undone.
    private async Task<(Func<Task> Undo, Func<Task<bool>> Undone)> PrepareAsync(Undo kind)
    {
        var library = Session.Current!;
        var now = app.Services.GetRequiredService<TimeProvider>().GetUtcNow();
        if (kind == Undo.DuplicateResolution)
        {
            var folder = Assert.Single(await library.Folders.GetAllAsync(Token));
            var copies = Enumerable.Range(0, 2)
                .Select(number => MediaItem.Discover(folder.Id, RelativePath.From($"copy{number}.jpg"), MediaType.Image, 1, now, now, null, now))
                .ToList();
            copies.ForEach(item => item.SetHashes(new FileHashes { ContentHash = 7 }));
            await library.Items.AddRangeAsync(copies, Token);
        }

        var ids = (await library.Items.GetIdsAsync(MediaItemFilter.All, 0, int.MaxValue, cancellationToken: Token)).ToList();
        switch (kind)
        {
            case Undo.BulkEdit:
                await Sender.Send(new EditMetadataCommand(ids, [new MetadataEdit.SetField(DescriptiveField.Title, FieldValue.FromText("Beach"))]), Token);
                app.Services.GetRequiredService<BulkUndoStore>().Set(ids.ToDictionary(id => id, id => new ItemMetadata(id).CaptureUserLayer()));
                return (() => Sender.Send(new UndoBulkEditCommand(), Token), () => UserTitlesAsync(ids, false));
            case Undo.ReviewAction:
                await Sender.Send(new ReviewItemsCommand(ids, ReviewAction.Accept), Token);
                return (() => Sender.Send(new UndoReviewActionCommand(), Token), async () =>
                    (await Session.Current!.Items.GetByIdsAsync(ids, Token)).All(item => item.ReviewStatus == ReviewStatus.Unreviewed));
            default:
                await Sender.Send(new EditMetadataCommand([ids[1]], [new MetadataEdit.AddTag("terrier")]), Token);
                while ((await library.Duplicates.ReconcileAsync(100, now, Token)).Hashes > 0)
                {
                }

                var group = Assert.Single(await library.Duplicates.GetGroupsAsync(null, 0, 10, Token));
                var resolved = await Sender.Send(new ResolveDuplicateGroupCommand(group.Id, ids[0], DuplicateResolutionOptions.Default), Token);
                Assert.NotEmpty((await library.Metadata.GetManyAsync([ids[0]], Token))[ids[0]].Tags);
                return (
                    () => Sender.Send(new UndoDuplicateResolutionCommand(resolved.ResolutionId!.Value), Token),
                    async () => (await library.Metadata.GetManyAsync([ids[0]], Token))[ids[0]].Tags.Count == 0);
        }
    }

    // Whether no item has the title of the bulk edit any more; each keeps the one of its AI run.
    private async Task<bool> UserTitlesAsync(IReadOnlyList<Id<MediaItem>> ids, bool expected) =>
        (await Session.Current!.Metadata.GetManyAsync(ids, Token)).Values
            .All(metadata => (metadata.GetEffectiveValue(DescriptiveField.Title)?.Value == FieldValue.FromText("Beach")) == expected);
}
