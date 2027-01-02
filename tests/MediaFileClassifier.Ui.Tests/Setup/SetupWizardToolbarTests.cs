using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Search;
using MediaFileClassifier.Ui.Setup;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.ViewModels.Browser;
using MediaFileClassifier.Ui.ViewModels.Setup;
using MediaFileClassifier.Ui.Views;
using MediaFileClassifier.UseCases.Libraries.CreateLibrary;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Setup;

/// <summary>
/// The toolbar, with the search box, is hidden while the setup wizard is open, as the side panels are (D1476, D848).
/// </summary>
public sealed class SetupWizardToolbarTests : IAsyncDisposable
{
    private readonly TestServices app = TestServices.Build(fullStack: true);

    private ShellRegions Regions => app.Services.GetRequiredService<ShellRegions>();

    private ISettingsStore Store => app.Services.GetRequiredService<ISettingsStore>();

    [Fact]
    public Task FirstRun_ALibraryOpenedUnderTheWizard_KeepsTheToolbarHidden_UntilGoToMyLibrary() => TestApp.RunAsync(async () =>
    {
        Store.SetValue(SetupWizardSettings.Step, nameof(WizardStepId.Library));
        var window = ShowWindow();
        var wizard = await WizardAsync(WizardStepId.Library);

        await CreateLibraryAsync();
        await TestWait.UntilAsync(() => Regions.Toolbar is not null, () => "the toolbar's content");
        AssertToolbarHidden(window);
        AssertSearchShortcutsDoNothing(window);

        await wizard.SkipCommand.ExecuteAsync(null);
        Assert.Equal(WizardStepId.Done, wizard.Current?.Id);
        AssertToolbarHidden(window);
        AssertSearchShortcutsDoNothing(window);

        wizard.FinishWizardCommand.Execute(null);

        await TestWait.UntilAsync(() => SearchBox(window) is { IsFocused: true }, () => $"Focused: {window.FocusManager!.GetFocusedElement()}");
        Assert.True(Area(window, "ToolbarArea").IsVisible);
        Assert.True(Area(window, "NavigationHost").IsVisible);
        window.Close();
    });

    [Fact]
    public Task Rerun_HidesTheToolbarWithThePanels_AndCloseBringsThemBack() => TestApp.RunAsync(async () =>
    {
        Store.SetValue(SetupWizardSettings.Completed, true);
        var window = ShowWindow();
        await CreateLibraryAsync();
        await TestWait.UntilAsync(() => Regions.Browser is ThumbnailGridViewModel, () => $"Browser is {Regions.Browser}");
        Dispatcher.UIThread.RunJobs();
        Execute(SearchCommands.FocusSearch);
        var box = SearchBox(window)!;
        Assert.True(box.IsFocused);

        Execute(SetupCommands.ShowSetupWizard);
        var wizard = await WizardAsync(WizardStepId.Hardware);

        AssertToolbarHidden(window);
        await TestWait.UntilAsync(() => !box.IsFocused, () => "the wizard takes the focus from the hidden box");
        AssertSearchShortcutsDoNothing(window);

        wizard.SkipSetupCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.True(Area(window, "ToolbarArea").IsVisible);
        Assert.True(Area(window, "NavigationHost").IsVisible);
        window.Close();
    });

    /// <inheritdoc />
    public ValueTask DisposeAsync() => app.DisposeAsync();

    private static Control Area(Window window, string name) =>
        window.GetVisualDescendants().OfType<Control>().Single(control => control.Name == name);

    private static TextBox? SearchBox(Window window) =>
        Area(window, "ToolbarArea").GetVisualDescendants().OfType<TextBox>().SingleOrDefault(box => box.Name == "SearchBox");

    private static void AssertToolbarHidden(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        Assert.False(Area(window, "ToolbarArea").IsVisible);
        Assert.False(Area(window, "NavigationHost").IsVisible);
    }

    // Ctrl+F, "/" and F6 leave the focus out of the hidden toolbar, and open no search popup.
    private void AssertSearchShortcutsDoNothing(Window window)
    {
        var area = Area(window, "ToolbarArea");
        Execute(SearchCommands.FocusSearch);
        window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
        window.KeyPressQwerty(PhysicalKey.Slash, RawInputModifiers.None);
        for (var i = 0; i < 4; i++)
        {
            window.KeyPressQwerty(PhysicalKey.F6, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.False(window.FocusManager!.GetFocusedElement() is Visual focused && area.IsVisualAncestorOf(focused));
        }

        Assert.False(app.Services.GetRequiredService<SearchBarViewModel>().Suggestions is { IsOpen: true });
    }

    private void Execute(string id) =>
        ((System.Windows.Input.ICommand)app.Services.GetRequiredService<CommandRegistry>()[id]).Execute(null);

    private MainWindow ShowWindow()
    {
        app.Services.GetRequiredService<LibraryShell>();
        var window = new MainWindow { DataContext = app.Services.GetRequiredService<MainWindowViewModel>(), Width = 1400, Height = 900 };
        window.DataTemplates.Add(app.Services.GetRequiredService<ViewLocator>());
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private async Task<SetupWizardViewModel> WizardAsync(WizardStepId step)
    {
        await TestWait.UntilAsync(
            () => Regions.Browser is SetupWizardViewModel wizard && wizard.Current?.Id == step,
            () => $"Browser is {Regions.Browser}");
        return (SetupWizardViewModel)Regions.Browser!;
    }

    private Task CreateLibraryAsync() =>
        app.Services.GetRequiredService<ISender>().Send(new CreateLibraryCommand("Family", app.Root), TestContext.Current.CancellationToken);
}
