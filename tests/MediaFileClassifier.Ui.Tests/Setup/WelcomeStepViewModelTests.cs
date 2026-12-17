using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Ui.ViewModels.Setup;
using MediaFileClassifier.UseCases.Updates;

namespace MediaFileClassifier.Ui.Tests.Setup;

/// <summary>
/// Tests for the welcome step's "Check for updates automatically" switch (D850, D874): it is S05's own setting, applied
/// with Next, and off and disabled in a build that can't update itself.
/// </summary>
public sealed class WelcomeStepViewModelTests
{
    private readonly InMemorySettingsStore store = new();

    [Fact]
    public async Task Next_SavesTheSwitchToTheUpdateSetting()
    {
        var step = new WelcomeStepViewModel(TestLocalizer.EnUs(), store, canUpdate: true);
        Assert.True(step.CheckForUpdates);

        step.CheckForUpdates = false;
        Assert.True(store.Get(UpdateSettings.CheckAutomatically));
        Assert.True(await step.ApplyAsync());

        Assert.False(store.Get(UpdateSettings.CheckAutomatically));
    }

    [Fact]
    public void ShowsTheCurrentSetting_NotTheDefault()
    {
        store.SetValue(UpdateSettings.CheckAutomatically, false);

        var step = new WelcomeStepViewModel(TestLocalizer.EnUs(), store, canUpdate: true);

        Assert.False(step.CheckForUpdates);
        Assert.False(step.IsNotInstalled);
    }

    [Fact]
    public async Task InABuildThatCantUpdate_TheSwitchIsDisabledWithSettingsText_AndNextLeavesTheSettingAlone()
    {
        var step = new WelcomeStepViewModel(TestLocalizer.EnUs(), store, canUpdate: false);

        Assert.False(step.CanUpdate);
        Assert.True(step.IsNotInstalled);
        Assert.False(step.CheckForUpdates);
        Assert.Equal("Updates work only in the installed app.", step.NotInstalledText);
        Assert.True(await step.ApplyAsync());

        Assert.True(store.Get(UpdateSettings.CheckAutomatically));
    }
}
