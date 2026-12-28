using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.ViewModels.Settings;
using MediaFileClassifier.Ui.Views.Settings;
using MediaFileClassifier.UseCases.Metadata.History.Pruning;

namespace MediaFileClassifier.Ui.Tests.Settings;

/// <summary>
/// Tests for Settings › Library › Edit history (E07-S07): the period, the size, Clear history and the question before
/// entries are deleted.
/// </summary>
public sealed class LibraryHistorySectionTests
{
    private readonly FakeBrowserSession session = new();
    private readonly HistorySettingsSender sender = new();
    private int removed;

    private LibraryHistorySectionViewModel Create() =>
        new(session, sender, TestLocalizer.EnUs(), () => removed++, post: action => action());

    private static void Choose(LibraryHistorySectionViewModel section, HistoryRetention retention) =>
        section.SelectedOption = section.Options.Single(option => option.Value == retention);

    [Fact]
    public async Task Loading_ShowsTheKeptPeriod_TheSize_AndPeriodsShortestFirst()
    {
        var section = Create();

        await section.AttachAsync();

        Assert.Equal(HistoryRetention.OneYear, section.SelectedOption?.Value);
        Assert.Equal(["30 days", "90 days", "1 year", "2 years", "Forever"], section.Options.Select(option => option.Label));
        Assert.Equal($"Uses {84.0:N1} MB", section.SizeText);
        Assert.True(section.AskClearCommand.CanExecute(null));
        Assert.Empty(sender.Changes);
    }

    [Fact]
    public async Task NothingToClear_DisablesClear()
    {
        sender.All = 0;
        var section = Create();

        await section.AttachAsync();

        Assert.False(section.AskClearCommand.CanExecute(null));
    }

    [Fact]
    public async Task AShorterPeriod_ThatDeletesEntries_AsksFirst()
    {
        var section = Create();
        await section.AttachAsync();

        Choose(section, HistoryRetention.NinetyDays);
        await section.Working;

        Assert.True(section.IsAsking);
        Assert.Equal("Delete history older than 90 days?", section.Question);
        Assert.Equal($"{1204:N0} changes will be deleted. This can't be undone.", section.QuestionDetail);
        Assert.Empty(sender.Changes);

        section.ConfirmDeleteCommand.Execute(null);
        await section.Working;

        Assert.Equal(new SetHistoryRetentionCommand(HistoryRetention.NinetyDays), Assert.Single(sender.Changes));
        Assert.False(section.IsAsking);
        Assert.Equal(HistoryRetention.NinetyDays, section.SelectedOption?.Value);
        Assert.Equal(1, removed);
    }

    [Fact]
    public async Task CancellingTheQuestion_KeepsThePeriod()
    {
        var section = Create();
        await section.AttachAsync();
        Choose(section, HistoryRetention.ThirtyDays);
        await section.Working;

        section.CancelDeleteCommand.Execute(null);

        Assert.False(section.IsAsking);
        Assert.Equal(HistoryRetention.OneYear, section.SelectedOption?.Value);
        Assert.Empty(sender.Changes);
        Assert.Equal(0, removed);
    }

    [Theory]
    [InlineData(HistoryRetention.Forever, 1204)]
    [InlineData(HistoryRetention.ThirtyDays, 0)]
    public async Task APeriodThatDeletesNothing_IsSetAtOnce(HistoryRetention retention, int prunable)
    {
        sender.Older = prunable;
        var section = Create();
        await section.AttachAsync();

        Choose(section, retention);
        await section.Working;

        Assert.False(section.IsAsking);
        Assert.Equal(new SetHistoryRetentionCommand(retention), Assert.Single(sender.Changes));
    }

    [Fact]
    public async Task ClearHistory_AsksFirst_ThenShowsItIsBusyUntilTheHistoryIsGone()
    {
        var section = Create();
        await section.AttachAsync();
        await section.AskClearCommand.ExecuteAsync(null);

        Assert.Equal("Clear all edit history?", section.Question);
        Assert.Equal($"{2000:N0} changes will be deleted. This can't be undone.", section.QuestionDetail);

        sender.Gate = new TaskCompletionSource();
        section.ConfirmDeleteCommand.Execute(null);

        Assert.True(section.IsDeleting);
        Assert.False(section.CanChoose);
        Assert.False(section.AskClearCommand.CanExecute(null));

        sender.All = 0;
        sender.Gate.SetResult();
        await section.Working;

        Assert.IsType<ClearHistoryCommand>(Assert.Single(sender.Changes));
        Assert.False(section.IsDeleting);
        Assert.False(section.AskClearCommand.CanExecute(null));
        Assert.Equal(1, removed);
    }

    [Fact]
    public async Task LeavingThePageWhileEntriesAreDeleted_StillShowsTheNewPeriod()
    {
        var section = Create();
        await section.AttachAsync();
        Choose(section, HistoryRetention.ThirtyDays);
        await section.Working;
        sender.Gate = new TaskCompletionSource();
        section.ConfirmDeleteCommand.Execute(null);

        section.Detach();
        await section.AttachAsync();
        sender.Gate.SetResult();
        await section.Working;

        Assert.Equal(HistoryRetention.ThirtyDays, section.SelectedOption?.Value);
    }

    [Fact]
    public async Task OneChange_IsWordedInTheSingular()
    {
        sender.All = 1;
        var section = Create();
        await section.AttachAsync();

        await section.AskClearCommand.ExecuteAsync(null);

        Assert.Equal("1 change will be deleted. This can't be undone.", section.QuestionDetail);
    }

    [Fact]
    public async Task AFailedDeletion_SaysSo_AndKeepsThePeriod()
    {
        var section = Create();
        await section.AttachAsync();
        Choose(section, HistoryRetention.ThirtyDays);
        await section.Working;
        sender.Fails = true;

        section.ConfirmDeleteCommand.Execute(null);
        await section.Working;

        Assert.Equal("Couldn't delete the history.", section.Status);
        Assert.Equal(HistoryRetention.OneYear, section.SelectedOption?.Value);
        Assert.False(section.IsDeleting);
        Assert.Equal(0, removed);
    }

    [Fact]
    public async Task ALibraryChange_DropsTheQuestion()
    {
        var section = Create();
        await section.AttachAsync();
        await section.AskClearCommand.ExecuteAsync(null);

        await session.SetCurrentAsync(null);

        Assert.False(section.IsAsking);
        Assert.False(section.CanChoose);
        Assert.Equal(string.Empty, section.SizeText);
        section.ConfirmDeleteCommand.Execute(null);
        Assert.Empty(sender.Changes);
    }

    [Fact]
    public Task AQuestion_FocusesCancel_AndEscAnswersItNo() => TestApp.RunAsync(async () =>
    {
        var section = Create();
        var view = new LibraryHistorySectionView { DataContext = section };
        var window = new Window { Width = 500, Height = 500, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        await section.AskClearCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        var cancel = view.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "CancelDeleteButton");
        Assert.True(cancel.IsFocused);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.False(section.IsAsking);
        Assert.Empty(sender.Changes);
        Assert.True(view.GetVisualDescendants().OfType<ComboBox>().Single().IsKeyboardFocusWithin);
        window.Close();
    });

    private sealed class HistorySettingsSender : FakeSender
    {
        public List<object> Changes { get; } = [];

        /// <summary>Gets or sets how many changes a shorter period deletes.</summary>
        public int Older { get; set; } = 1204;

        /// <summary>Gets or sets how many changes clearing deletes.</summary>
        public int All { get; set; } = 2000;

        public bool Fails { get; set; }

        /// <summary>Gets or sets what holds a change back until the test lets it go.</summary>
        public TaskCompletionSource? Gate { get; set; }

        public override async Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default)
        {
            if (Fails)
            {
                throw new IOException("The database can't be written.");
            }

            if (Gate is { } gate)
            {
                await gate.Task;
            }

            Changes.Add(request);
        }

        protected override object? Handle(object request) => request switch
        {
            GetHistorySettingsQuery => new HistorySettings(HistoryRetention.OneYear, DateTimeOffset.UnixEpoch),
            GetHistorySizeQuery => 84L * 1024 * 1024,
            CountPrunableHistoryQuery query => query.Retention is null ? All : Older,
            _ => base.Handle(request),
        };
    }
}
