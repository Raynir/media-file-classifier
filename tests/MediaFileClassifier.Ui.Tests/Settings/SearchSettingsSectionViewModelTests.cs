using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Tests.Browser;
using MediaFileClassifier.Ui.ViewModels.Settings;
using MediaFileClassifier.UseCases.Search.History;
using MediaFileClassifier.UseCases.Search.History.ClearRecentSearches;

namespace MediaFileClassifier.Ui.Tests.Settings;

/// <summary>
/// Tests for the recent searches in the Settings "Search" page (E09-S08-T03, D779, D780): turning remembering off asks
/// what to do with the searches kept, "Clear history…" asks once, and the setting is app-wide.
/// </summary>
public sealed class SearchSettingsSectionViewModelTests : IDisposable
{
    private readonly InMemorySettingsStore store = new();
    private readonly FakeBrowserSession session = new();
    private readonly ClearingSender sender = new();
    private readonly SearchSettingsSectionViewModel section;

    public SearchSettingsSectionViewModelTests() =>
        section = new SearchSettingsSectionViewModel(store, session, sender, TestLocalizer.EnUs(), action => action());

    public void Dispose() => section.Dispose();

    private bool Remembered => store.Get(SearchHistorySettings.RememberRecent);

    [Fact]
    public void ByDefault_RecentSearchesAreRemembered_AndNothingIsAsked()
    {
        Assert.True(section.RememberRecent);
        Assert.False(section.IsAskingDisable);
        Assert.False(section.IsAskingClear);
        Assert.False(section.IsOff);
        Assert.True(Remembered);
    }

    [Fact]
    public void TurningOff_Asks_AndChangesNothingUntilAnswered()
    {
        section.RememberRecent = false;

        Assert.True(section.IsAskingDisable);
        Assert.False(section.RememberRecent);
        Assert.True(Remembered);
        Assert.False(section.IsOff);
    }

    [Fact]
    public async Task DeleteThem_TurnsItOff_AndClearsTheHistory()
    {
        section.RememberRecent = false;

        section.DeleteThemCommand.Execute(null);
        await section.Clearing;

        Assert.False(Remembered);
        Assert.False(section.RememberRecent);
        Assert.True(section.IsOff);
        Assert.False(section.IsAskingDisable);
        Assert.Equal(1, sender.Clears);
        Assert.Equal("Recent searches cleared.", section.Status);
    }

    [Fact]
    public void KeepThem_TurnsItOff_WithoutClearing()
    {
        section.RememberRecent = false;

        section.KeepThemCommand.Execute(null);

        Assert.False(Remembered);
        Assert.True(section.IsOff);
        Assert.Equal(0, sender.Clears);
    }

    [Fact]
    public void CancelOnTheDisableQuestion_KeepsRememberingOn()
    {
        section.RememberRecent = false;

        section.CancelDisableCommand.Execute(null);

        Assert.True(Remembered);
        Assert.True(section.RememberRecent);
        Assert.False(section.IsAskingDisable);
        Assert.Equal(0, sender.Clears);
    }

    [Fact]
    public void TurningBackOn_StoresIt_WithoutAsking()
    {
        section.RememberRecent = false;
        section.KeepThemCommand.Execute(null);

        section.RememberRecent = true;

        Assert.True(Remembered);
        Assert.False(section.IsAskingDisable);
        Assert.False(section.IsOff);
    }

    [Fact]
    public async Task ClearHistory_AsksOnce_ThenClears_AndCancelClearsNothing()
    {
        section.AskClearCommand.Execute(null);
        Assert.True(section.IsAskingClear);

        section.CancelClearCommand.Execute(null);
        Assert.False(section.IsAskingClear);
        Assert.Equal(0, sender.Clears);

        section.AskClearCommand.Execute(null);
        section.ConfirmClearCommand.Execute(null);
        await section.Clearing;

        Assert.False(section.IsAskingClear);
        Assert.Equal(1, sender.Clears);
        Assert.Equal("Recent searches cleared.", section.Status);
        Assert.True(Remembered);
    }

    [Fact]
    public async Task ClearHistory_NeedsAnOpenLibrary_AndFollowsLibrarySwitches()
    {
        await session.SetCurrentAsync(null);

        Assert.False(section.HasLibrary);
        Assert.False(section.AskClearCommand.CanExecute(null));

        await session.SetCurrentAsync(new FakeBrowserSession().Current);

        Assert.True(section.HasLibrary);
        Assert.True(section.AskClearCommand.CanExecute(null));
    }

    [Fact]
    public void ASettingChangedElsewhere_IsShown()
    {
        store.SetValue(SearchHistorySettings.RememberRecent, false);

        Assert.False(section.RememberRecent);
        Assert.True(section.IsOff);
    }

    [Fact]
    public async Task ClearHistory_ThatFails_SaysSoInsteadOfCleared()
    {
        sender.Fails = true;

        section.AskClearCommand.Execute(null);
        section.ConfirmClearCommand.Execute(null);
        await section.Clearing;

        Assert.Equal("Couldn't clear the recent searches.", section.Status);
    }

    private sealed class ClearingSender : FakeSender
    {
        public bool Fails { get; set; }

        public int Clears { get; private set; }

        protected override object? Handle(object request)
        {
            Assert.IsType<ClearRecentSearchesCommand>(request);
            Clears++;
            return Fails ? throw new InvalidOperationException("The database can't be written.") : 1;
        }
    }
}
