using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.Controls;

namespace MediaFileClassifier.Ui.Tests.Controls;

/// <summary>
/// Tests for <see cref="OverlayCardHost"/> (MFC-1160): Esc and the scrim close it, the focus moves in and back, Tab
/// stays inside.
/// </summary>
public sealed class OverlayCardHostTests
{
    [Fact]
    public Task Esc_RunsTheCloseCommand() => Run((window, host, opener, closed) =>
    {
        host.IsVisible = true;
        Dispatcher.UIThread.RunJobs();

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);

        Assert.Equal(1, closed.Count);
    });

    [Fact]
    public Task ClickOnTheScrim_RunsTheCloseCommand_ButAClickOnTheCardDoesNot() => Run((window, host, opener, closed) =>
    {
        host.IsVisible = true;
        Dispatcher.UIThread.RunJobs();
        var card = host.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_Card");
        var scrim = host.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_Scrim");

        window.MouseDown(card.TranslatePoint(new(5, 5), window)!.Value, MouseButton.Left);
        window.MouseUp(card.TranslatePoint(new(5, 5), window)!.Value, MouseButton.Left);
        Assert.Equal(0, closed.Count);

        window.MouseDown(scrim.TranslatePoint(new(2, 2), window)!.Value, MouseButton.Left);
        window.MouseUp(scrim.TranslatePoint(new(2, 2), window)!.Value, MouseButton.Left);
        Assert.Equal(1, closed.Count);
    });

    [Fact]
    public Task Opening_FocusesTheCard_AndClosing_GivesTheFocusBack() => Run((window, host, opener, closed) =>
    {
        opener.Focus();
        Dispatcher.UIThread.RunJobs();
        Assert.Same(opener, window.FocusManager!.GetFocusedElement());

        host.IsVisible = true;
        Dispatcher.UIThread.RunJobs();
        var card = host.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_Card");
        Assert.Same(card, window.FocusManager.GetFocusedElement());

        host.IsVisible = false;
        Dispatcher.UIThread.RunJobs();
        Assert.Same(opener, window.FocusManager.GetFocusedElement());
    });

    [Fact]
    public Task Tab_StaysInsideTheCard() => Run((window, host, opener, closed) =>
    {
        host.IsVisible = true;
        Dispatcher.UIThread.RunJobs();
        var inside = host.GetVisualDescendants().OfType<Button>().Select(button => (IInputElement)button).ToList();

        for (var i = 0; i < 6; i++)
        {
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            var focused = window.FocusManager!.GetFocusedElement();
            Assert.NotSame(opener, focused);
            Assert.True(focused is null || ReferenceEquals(focused, host) || (focused as Visual)?.GetVisualAncestors().Contains(host) == true);
        }

        Assert.NotEmpty(inside);
    });

    [Fact]
    public Task NoCloseCommand_EscDoesNothing() => Run((window, host, opener, closed) =>
    {
        host.CloseCommand = null;
        host.IsVisible = true;
        Dispatcher.UIThread.RunJobs();

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);

        Assert.Equal(0, closed.Count);
        Assert.True(host.IsVisible);
    });

    private static Task Run(Action<Window, OverlayCardHost, Button, CountingCommand> test) => TestApp.RunAsync(() =>
    {
        var closed = new CountingCommand();
        var opener = new Button { Content = "Open" };
        var host = new OverlayCardHost
        {
            IsVisible = false,
            CloseCommand = closed,
            Title = "Card",
            Content = new StackPanel { Children = { new Button { Content = "One" }, new Button { Content = "Two" } } },
        };
        var window = new Window
        {
            Width = 800,
            Height = 600,
            Content = new Panel { Children = { new StackPanel { Children = { opener, new Button { Content = "Behind" } } }, host } },
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            test(window, host, opener, closed);
        }
        finally
        {
            window.Close();
        }
    });

    private sealed class CountingCommand : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public int Count { get; private set; }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => Count++;
    }
}
