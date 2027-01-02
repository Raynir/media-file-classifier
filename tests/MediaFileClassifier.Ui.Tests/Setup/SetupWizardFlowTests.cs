using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Settings;
using MediaFileClassifier.Ui.Setup;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.ViewModels.Libraries;
using MediaFileClassifier.Ui.ViewModels.Settings;
using MediaFileClassifier.Ui.ViewModels.Setup;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Setup;

/// <summary>
/// End-to-end tests of where the setup wizard shows (E19-S07-T01, D843, D844, D849): in place of the welcome screen on
/// the first launch, not again once completed, as a "Finish setting up" banner after a first run was left midway, and
/// over the open page when rerun from Help or Settings, which comes back when the wizard closes.
/// </summary>
public sealed class SetupWizardFlowTests : IAsyncDisposable
{
    private readonly TestServices app = TestServices.Build(fullStack: true);

    private ShellRegions Regions => app.Services.GetRequiredService<ShellRegions>();

    private ISettingsStore Store => app.Services.GetRequiredService<ISettingsStore>();

    // The view binds to the wizard's step as soon as the wizard is shown (MFC-1262).
    [Fact]
    public Task Open_HasPickedTheStep_BeforeTheWizardShows() => TestApp.RunAsync(() =>
    {
        var shown = new List<bool>();
        Regions.PropertyChanged += (_, _) =>
        {
            if (Regions.Browser is SetupWizardViewModel wizard)
            {
                shown.Add(wizard.Current is not null);
            }
        };

        app.Services.GetRequiredService<SetupWizardHost>().Open(SetupWizardMode.FirstRun);

        Assert.NotEmpty(shown);
        Assert.All(shown, Assert.True);
    });

    [Fact]
    public Task FirstLaunch_ShowsTheWizard_AndSkipSetupLeavesTheWelcomeScreenForGood() => TestApp.RunAsync(async () =>
    {
        app.Services.GetRequiredService<LibraryShell>();

        await TestWait.UntilAsync(() => Regions.Browser is SetupWizardViewModel, () => $"Browser is {Regions.Browser}");
        var wizard = (SetupWizardViewModel)Regions.Browser!;
        Assert.Equal((SetupWizardMode.FirstRun, WizardStepId.Welcome), (wizard.Mode, wizard.Current?.Id));
        Assert.Null(Regions.Toolbar);

        wizard.SkipSetupCommand.Execute(null);

        Assert.IsType<WelcomeViewModel>(Regions.Browser);
        Assert.True(Store.Get(SetupWizardSettings.Completed));
        Assert.False(app.Services.GetRequiredService<SetupWizardHost>().ShouldShowOnLaunch(0));
    });

    [Fact]
    public Task Completed_FirstLaunchShowsTheWelcomeScreen() => TestApp.RunAsync(async () =>
    {
        Store.SetValue(SetupWizardSettings.Completed, true);
        var welcome = app.Services.GetRequiredService<WelcomeViewModel>();
        app.Services.GetRequiredService<LibraryShell>();

        await welcome.RefreshAsync();

        Assert.IsType<WelcomeViewModel>(Regions.Browser);
        Assert.False(welcome.ShowFinishSetup);
    });

    [Fact]
    public Task LeftMidway_WithARecentLibrary_TheWelcomeScreenOffersToFinish_AndContinueResumes() => TestApp.RunAsync(async () =>
    {
        await CreateLibraryAsync();
        await app.Services.GetRequiredService<ILibrarySession>().SetCurrentAsync(null);
        Store.SetValue(SetupWizardSettings.Step, nameof(WizardStepId.Models));
        var welcome = app.Services.GetRequiredService<WelcomeViewModel>();
        app.Services.GetRequiredService<LibraryShell>();

        await welcome.RefreshAsync();
        Assert.IsType<WelcomeViewModel>(Regions.Browser);
        Assert.True(welcome.ShowFinishSetup);

        welcome.ContinueSetupCommand.Execute(null);

        var wizard = Assert.IsType<SetupWizardViewModel>(Regions.Browser);
        await TestWait.UntilAsync(() => wizard.Current?.Id == WizardStepId.Models, () => $"Current is {wizard.Current?.Id}");
        Assert.False(welcome.ShowFinishSetup);
    });

    [Fact]
    public Task LeftMidway_Dismiss_CompletesSetup() => TestApp.RunAsync(async () =>
    {
        await CreateLibraryAsync();
        await app.Services.GetRequiredService<ILibrarySession>().SetCurrentAsync(null);
        Store.SetValue(SetupWizardSettings.Step, nameof(WizardStepId.Hardware));
        var welcome = app.Services.GetRequiredService<WelcomeViewModel>();
        await welcome.RefreshAsync();

        welcome.DismissSetupCommand.Execute(null);

        Assert.False(welcome.ShowFinishSetup);
        Assert.True(Store.Get(SetupWizardSettings.Completed));
    });

    [Fact]
    public Task HelpSetupWizard_OverAnOpenLibrary_ReplacesTheBrowser_AndCloseBringsItBack() => TestApp.RunAsync(async () =>
    {
        Store.SetValue(SetupWizardSettings.Completed, true);
        app.Services.GetRequiredService<LibraryShell>();
        await CreateLibraryAsync();
        await TestWait.UntilAsync(() => Regions.Browser is ThumbnailGridViewModel, () => $"Browser is {Regions.Browser}");
        var grid = Regions.Browser;

        var command = app.Services.GetRequiredService<CommandRegistry>()[SetupCommands.ShowSetupWizard];
        Assert.Equal(CommandGroups.Help, command.Group);
        ((System.Windows.Input.ICommand)command).Execute(null);

        var wizard = Assert.IsType<SetupWizardViewModel>(Regions.Browser);
        Assert.Equal(SetupWizardMode.Rerun, wizard.Mode);
        await TestWait.UntilAsync(() => wizard.Current?.Id == WizardStepId.Hardware, () => $"Current is {wizard.Current?.Id}");
        Assert.NotNull(Regions.Toolbar);

        wizard.SkipSetupCommand.Execute(null);

        Assert.Same(grid, Regions.Browser);
        Assert.Null(app.Services.GetRequiredService<SetupWizardHost>().Current);
    });

    [Fact]
    public Task SettingsRunSetupAgain_IsASectionOfAiAndModels_AndOpensTheRerun() => TestApp.RunAsync(() =>
    {
        Store.SetValue(SetupWizardSettings.Completed, true);
        app.Services.GetRequiredService<LibraryShell>();
        var section = Assert.Single(app.Services.GetServices<CustomSettingsSection>(), section => section.LabelKey == "Setting_SetupWizard_Heading");
        Assert.Equal(SettingCategories.AiModels, section.Category);
        var runAgain = Assert.IsType<RunSetupAgainViewModel>(section.CreateViewModel());
        _ = app.Services.GetService<SettingsWindowPresenter>();

        runAgain.RunSetupAgainCommand.Execute(null);

        Assert.Equal(SetupWizardMode.Rerun, Assert.IsType<SetupWizardViewModel>(Regions.Browser).Mode);
        Assert.True(Store.Get(SetupWizardSettings.Completed));
    });

    /// <inheritdoc />
    public ValueTask DisposeAsync() => app.DisposeAsync();

    private Task CreateLibraryAsync() =>
        app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Family", app.Root), TestContext.Current.CancellationToken);
}
