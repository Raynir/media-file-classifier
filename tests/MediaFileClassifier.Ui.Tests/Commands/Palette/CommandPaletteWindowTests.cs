using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.Commands.Palette;
using MediaFileClassifier.Ui.ViewModels;
using MediaFileClassifier.Ui.Views;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Commands.Palette;

/// <summary>
/// Tests for the command palette in the window with every command of the app (E13-S09).
/// </summary>
public sealed class CommandPaletteWindowTests
{
    [Fact]
    public Task ListedLabels_AreUnique_AndNeverABareUndoOrDetails() => RunInWindowAsync((_, viewModel) =>
    {
        var palette = viewModel.Palette!;
        var labels = palette.Listed().Select(palette.LabelOf).ToList();

        Assert.Empty(labels.GroupBy(label => label, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1).Select(group => group.Key));
        Assert.DoesNotContain(labels, label => label is "Undo" or "Details" or "Rename…" or "Delete…");
        Assert.DoesNotContain(labels, label => label.StartsWith('!'));
        Assert.Contains("Collections", palette.Listed().Where(command => command.PaletteGroupKey == "Palette_Collections").Select(_ => "Collections"));
    });

    [Fact]
    public Task CtrlK_Opens_TypingFinds_AndEscapeGivesTheFocusBack() => RunInWindowAsync((window, viewModel) =>
    {
        var before = window.FocusManager!.GetFocusedElement();

        Press(window, PhysicalKey.K, RawInputModifiers.Control);

        var box = Box(window);
        Assert.True(viewModel.Palette!.State.IsOpen);
        Assert.Same(box, window.FocusManager.GetFocusedElement());
        Assert.NotEmpty(viewModel.Palette.Rows);

        window.KeyTextInput("status");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Status bar", Highlighted(viewModel).Label);
        Assert.True(Highlighted(viewModel).IsChecked);

        Press(window, PhysicalKey.Escape);
        Assert.False(viewModel.Palette.State.IsOpen);
        Assert.Same(before, window.FocusManager.GetFocusedElement());
    });

    [Fact]
    public Task Enter_ClosesAndRunsTheCommand() => RunInWindowAsync((window, viewModel) =>
    {
        Press(window, PhysicalKey.K, RawInputModifiers.Control);
        window.KeyTextInput("status bar");

        Press(window, PhysicalKey.Enter);

        Assert.False(viewModel.Palette!.State.IsOpen);
        Assert.False(viewModel.Layout.IsStatusBarVisible);
    });

    [Fact]
    public Task WhileOpen_OtherShortcutsDoNothing_AndCtrlKCloses() => RunInWindowAsync((window, viewModel) =>
    {
        var shown = viewModel.Layout.Navigation.IsShown;
        Press(window, PhysicalKey.K, RawInputModifiers.Control);

        Press(window, PhysicalKey.Digit1, RawInputModifiers.Control);
        Press(window, PhysicalKey.Tab);

        Assert.Equal(shown, viewModel.Layout.Navigation.IsShown);
        Assert.Same(Box(window), window.FocusManager!.GetFocusedElement());
        Press(window, PhysicalKey.K, RawInputModifiers.Control);
        Assert.False(viewModel.Palette!.State.IsOpen);
    });

    [Fact]
    public Task DoesNotOpenOverTheShortcutReference() => RunInWindowAsync((_, viewModel) =>
    {
        viewModel.Shortcuts.State.IsOpen = true;

        viewModel.Palette!.State.IsOpen = true;

        Assert.False(viewModel.Palette.State.IsOpen);
    });

    [Fact]
    public Task APressOutsideTheCard_Closes() => RunInWindowAsync((window, viewModel) =>
    {
        Press(window, PhysicalKey.K, RawInputModifiers.Control);

        window.MouseDown(new Point(20, 500), MouseButton.Left);
        window.MouseUp(new Point(20, 500), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.False(viewModel.Palette!.State.IsOpen);
    });

    [Fact]
    public Task AClickOnAGreyedRow_LeavesTheFocusInTheBox() => RunInWindowAsync((window, viewModel) =>
    {
        Press(window, PhysicalKey.K, RawInputModifiers.Control);
        window.KeyTextInput("move to start");
        Dispatcher.UIThread.RunJobs();
        var row = window.GetVisualDescendants().OfType<ListBoxItem>()
            .First(item => item.DataContext is PaletteEntry { IsAvailable: false });
        var at = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;

        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.True(viewModel.Palette!.State.IsOpen);
        Assert.Same(Box(window), window.FocusManager!.GetFocusedElement());
    });

    private static PaletteEntry Highlighted(MainWindowViewModel viewModel)
        => (PaletteEntry)viewModel.Palette!.Rows[viewModel.Palette.Highlighted];

    private static TextBox Box(Window window)
        => window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "SearchBox" && box.FindAncestorOfType<Ui.Views.Palette.CommandPaletteView>() is not null);

    private static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private static Task RunInWindowAsync(Action<Window, MainWindowViewModel> test) => TestApp.RunAsync(async () =>
    {
        await using var services = TestServices.Build(fullStack: true);
        var viewModel = services.Services.GetRequiredService<MainWindowViewModel>();
        var window = new MainWindow { DataContext = viewModel, Width = 1280, Height = 800 };
        window.DataTemplates.Add(services.Services.GetRequiredService<ViewLocator>());

        // Built here, as the app's window does: the keymap's shortcuts need a handler on the window.
        new Ui.Shortcuts.ShortcutHandler(
            services.Services.GetRequiredService<Ui.Shortcuts.Keymap>(),
            services.Services.GetRequiredService<Ui.Shortcuts.ShortcutReferenceState>(),
            palette: services.Services.GetRequiredService<CommandPaletteState>()).Attach(window);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            test(window, viewModel);
        }
        finally
        {
            window.Close();
        }
    });
}
