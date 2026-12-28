using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.History;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.ViewModels.Details;
using static MediaFileClassifier.Ui.Tests.History.HistoryTestData;

namespace MediaFileClassifier.Ui.Tests.History;

public sealed class HistoryTabViewModelTests
{
    private readonly HistorySender sender = new();
    private readonly HistoryNotifications notifications = new();

    [Fact]
    public async Task Cards_ShowTitles_TagSigns_BlockedValues_AndCloseAfterThreeRows()
    {
        sender.Entries.Add(Entry(
            MetadataOperationKind.Edit,
            Field(DescriptiveField.Title, "Cat on a sofa", "Murka asleep"),
            Field(DescriptiveField.Description, "a", "b", HistoryRestoreState.Current),
            Field(DescriptiveField.Summary, "same", "same"),
            Field(DescriptiveField.Notes, "c", "d"),
            Tag("sleeping", MetadataState.None, Text(MetadataChangeSource.Edited, "sleeping")),
            Tag("lying", Text(MetadataChangeSource.AI, "lying"), MetadataState.None),
            Tag("dog", MetadataState.None, Text(MetadataChangeSource.Rejected, "dog")),
            Tag("cat", Text(MetadataChangeSource.AI, "cat"), Text(MetadataChangeSource.Accepted, "cat"))));

        var history = await Open();

        var card = Assert.Single(history.Changes);
        Assert.Equal("You edited", card.Title);
        Assert.Equal("Today", card.Day);
        Assert.Equal(5, card.Rows.Count);
        Assert.Equal(3, card.VisibleRows.Count);
        Assert.Equal("Show 2 more fields", card.MoreText);
        Assert.True(card.CanRestoreAll);
        Assert.Equal("Current value", card.Rows[1].Blocked);
        Assert.False(card.Rows[1].CanRestore);
        Assert.Null(card.Rows[0].WasSource);
        Assert.NotNull(card.Rows[2].WasSource);
        Assert.Equal("+ sleeping   − lying   ⊘ dog   ✓ cat", card.Rows[4].Tags);

        history.ToggleOpenCommand.Execute(card);

        Assert.Equal(5, card.VisibleRows.Count);
        Assert.Equal("Show less", card.MoreText);
    }

    [Fact]
    public async Task ReadsOnlyWhileOpen_AndARefreshKeepsTheCards()
    {
        sender.Entries.Add(Entry(MetadataOperationKind.Edit, Field(DescriptiveField.Title, "a", "b")));
        var history = Create();
        history.SetItem(Item, null);
        Assert.Equal(0, sender.Reads);

        history.SetOpen(true);
        await history.Loading;
        var card = history.Changes[0];
        card.IsOpen = true;
        sender.Entries.Insert(0, Entry(MetadataOperationKind.Restore, Field(DescriptiveField.Title, "b", "a")));
        history.OnChanged([Id<MediaItem>.New()]);
        Assert.Equal(1, sender.Reads);
        history.OnChanged([Item]);
        await history.Loading;

        Assert.Equal(["Restored", "You edited"], history.Changes.Select(change => change.Title));
        Assert.Same(card, history.Changes[1]);
        Assert.True(card.IsOpen);
        Assert.Null(history.Changes[1].Day);
    }

    [Fact]
    public async Task EmptyAndFailed_AreStates_AndTryAgainReads()
    {
        sender.Failure = new InvalidOperationException();
        var history = await Open();
        Assert.Equal(HistoryTabState.Failed, history.State);

        sender.Failure = null;
        history.RetryCommand.Execute(null);
        await history.Loading;

        Assert.Equal(HistoryTabState.Empty, history.State);
    }

    [Fact]
    public async Task Restore_AsksFirst_ThenWrites_AndItsToastUndoes()
    {
        var history = await OpenOneTitle();
        var written = Id<MetadataOperation>.New();
        sender.Result = new HistoryRestoreResult(written, [MetadataKey.Of(DescriptiveField.Title)], 0);
        sender.Undone = new(0, 1, 1);

        await Ask(history);

        var popup = history.Popup!;
        Assert.Equal("Restore Title?", popup.Title);
        Assert.Equal("The field follows the AI again.", popup.Outcome);
        Assert.Empty(sender.Restores);

        popup.ConfirmCommand.Execute(null);
        await history.Restoring;

        Assert.Null(history.Popup);
        Assert.Single(sender.Restores);
        var toast = Assert.Single(notifications.Raised);
        Assert.Equal("Title restored.", toast.Message);

        await toast.Action!.Run!();

        Assert.Equal(written, Assert.Single(sender.Undos).OperationId);
        Assert.Equal("1 value was changed again and wasn't undone.", notifications.Raised[1].Message);
    }

    [Fact]
    public async Task Restore_OfAPrunedEntry_SaysSo_AndReadsAgain()
    {
        var history = await OpenOneTitle();
        sender.Preview = null;

        await history.AskAsync(history.Changes[0], HistoryRestoreTarget.All);
        await history.Loading;

        Assert.Null(history.Popup);
        Assert.Equal("This change is no longer in the history.", Assert.Single(notifications.Raised).Message);
        Assert.Equal(2, sender.Reads);
    }

    [Fact]
    public async Task Restore_OfAFileHiddenByNow_ShowsThePicture()
    {
        var history = await OpenOneTitle();
        var picture = Id<MediaItem>.New();
        Id<MediaItem>? shown = null;
        history.ShowPicture = id =>
        {
            shown = id;
            return Task.CompletedTask;
        };
        sender.Result = new HistoryRestoreResult(Id<MetadataOperation>.New(), [], 0) { HiddenBehind = picture };

        await Ask(history);
        history.Popup!.ConfirmCommand.Execute(null);
        await history.Restoring;

        Assert.Equal(picture, shown);
        Assert.Equal("This RAW file is now paired with a picture, so nothing was restored.", Assert.Single(notifications.Raised).Message);
    }

    [Fact]
    public async Task Restore_WithUnsavedChanges_AsksAboutThemFirst()
    {
        var history = await OpenOneTitle();
        var dropped = false;
        history.HasUnsaved = _ => !dropped;
        history.DiscardUnsaved = _ => dropped = true;

        await Ask(history);
        Assert.True(history.Popup!.IsUnsaved);

        history.Popup.DiscardCommand.Execute(null);
        await history.Restoring;

        Assert.True(dropped);
        Assert.True(history.Popup!.IsQuestion);
    }

    [Fact]
    public async Task Restore_ThatFails_OffersToTryAgain()
    {
        var history = await OpenOneTitle();
        await Ask(history);
        sender.Failure = new InvalidOperationException();

        history.Popup!.ConfirmCommand.Execute(null);
        await history.Restoring;

        var toast = Assert.Single(notifications.Raised);
        Assert.Equal("Couldn't restore Title. Nothing was changed.", toast.Message);
        Assert.Equal("Try again", toast.Action!.Label);
    }

    [Fact]
    public async Task TryAgain_AfterAFailedQuestion_Asks_AndWritesNothing()
    {
        var history = await OpenOneTitle();
        sender.PreviewFailure = new InvalidOperationException();
        await Ask(history);
        sender.PreviewFailure = null;

        await Assert.Single(notifications.Raised).Action!.Run!();

        Assert.True(history.Popup!.IsQuestion);
        Assert.Empty(sender.Restores);
    }

    [Fact]
    public async Task TryAgain_AfterAFailedRestore_AsksAboutChangesMadeSince()
    {
        var history = await OpenOneTitle();
        await Ask(history);
        sender.Failure = new InvalidOperationException();
        history.Popup!.ConfirmCommand.Execute(null);
        await history.Restoring;
        history.HasUnsaved = _ => true;

        await Assert.Single(notifications.Raised).Action!.Run!();

        Assert.True(history.Popup!.IsUnsaved);
        Assert.Single(sender.Restores);
    }

    private HistoryTabViewModel Create() => new(sender, TestLocalizer.EnUs(), notifications, clock: new ManualClock(Now));

    private async Task<HistoryTabViewModel> Open()
    {
        var history = Create();
        history.SetOpen(true);
        history.SetItem(Item, null);
        await history.Loading;
        return history;
    }

    private Task<HistoryTabViewModel> OpenOneTitle()
    {
        sender.Entries.Add(Entry(MetadataOperationKind.Edit, Field(DescriptiveField.Title, "Cat on a sofa", "Murka asleep")));
        sender.Preview = new HistoryRestorePreview(
            Now,
            [
                new HistoryRestoreValue(
                    MetadataKey.Of(DescriptiveField.Title),
                    Text(MetadataChangeSource.Edited, "Murka asleep"),
                    Text(MetadataChangeSource.AI, "Cat on a sofa"),
                    false,
                    null),
            ],
            0);
        return Open();
    }

    private static Task Ask(HistoryTabViewModel history) =>
        history.AskAsync(history.Changes[0], HistoryRestoreTarget.Of(MetadataKey.Of(DescriptiveField.Title)));
}
