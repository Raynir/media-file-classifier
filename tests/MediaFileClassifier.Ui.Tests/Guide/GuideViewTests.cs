using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Shortcuts;
using MediaFileClassifier.Ui.Views.Guide;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Guide;

public sealed class GuideViewTests
{
    [Fact]
    public Task ATopic_HasItsHeadingsContentsBoxAndButtons_AndNoLinkLeavesTheApp() => InWindow((rig, window, view) =>
    {
        var texts = view.GetVisualDescendants().OfType<SelectableTextBlock>().ToList();

        Assert.Equal(1, AutomationProperties.GetHeadingLevel(texts.Single(text => Text(text) == "Add folders and files")));
        Assert.Equal(2, AutomationProperties.GetHeadingLevel(texts.Single(text => Text(text) == "Drag and drop")));
        Assert.NotNull(Find<Border>(view, "ContentsBox"));
        Assert.All(view.GetVisualDescendants().OfType<HyperlinkButton>(), link => Assert.Null(link.NavigateUri));
        var add = CommandButton(view, "Back up");
        Assert.False(add.IsEffectivelyEnabled);
        Assert.NotNull(ToolTip.GetTip(add));
        Assert.Contains((string)ToolTip.GetTip(add)!, AutomationProperties.GetName(add), StringComparison.Ordinal);
    });

    [Fact]
    public Task AMissingPicture_LeavesItsCaption() => InWindow((rig, window, view) =>
    {
        Assert.Contains(view.GetVisualDescendants().OfType<SelectableTextBlock>(), text => Text(text) == "Above your media.");
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<Image>(), image => image.Name is null && image.Source is not null);
        Assert.Equal(("add-files/main", false), rig.Pictures.Asked[^1]);
    });

    [Fact]
    public Task APicture_FollowsTheTheme_OpensAtFullSize_AndEscClosesIt() => InWindow((rig, window, view) =>
    {
        using var bitmap = new WriteableBitmap(new PixelSize(8, 8), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        rig.Pictures.Find = (_, _) => bitmap;
        window.RequestedThemeVariant = ThemeVariant.Dark;
        Run();

        Assert.Equal(("add-files/main", true), rig.Pictures.Asked[^1]);
        var picture = view.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Two buttons");
        picture.Focus();
        Press(window, PhysicalKey.Enter);
        var overlay = Find<Border>(view, "PictureOverlay");
        Assert.True(overlay.IsVisible);

        Press(window, PhysicalKey.Escape);
        Assert.False(overlay.IsVisible);
        Assert.True(window.IsVisible);
    });

    [Fact]
    public Task AKeyTag_ShowsTheCurrentShortcut_AndAppearsWhenACommandGetsOne() => InWindow((rig, window, view) =>
    {
        var palette = rig.Commands["view.command-palette"];
        var add = rig.Commands["library.back-up"];
        add.SetShortcut(new KeyGesture(Key.J), "J");
        Run();

        Assert.Contains(KeyTags(view), tag => tag == "J");
        Assert.Contains(KeyTags(view), tag => tag == palette.GestureText);
        add.SetShortcut(new KeyGesture(Key.K), "Ctrl+Alt+K");
        Run();
        Assert.Contains(KeyTags(view), tag => tag == "Ctrl+Alt+K");
        Assert.DoesNotContain(KeyTags(view), tag => tag == "J");
        var key = view.GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == "Ctrl+Alt+K");
        Assert.Equal("shortcut Ctrl+Alt+K", AutomationProperties.GetName(key));
    });

    [Fact]
    public Task WithADialogOpen_CommandButtonsAndSettingsLinksAreGrey() => InWindow((rig, window, view) =>
    {
        var button = CommandButton(view, "Command palette");
        var link = Link(view, "the settings");
        Assert.True(button.IsEffectivelyEnabled);
        Assert.True(link.IsEffectivelyEnabled);
        Click(button);
        Click(link);

        rig.Host.SetDialogOpen(true);
        Run();
        Assert.False(button.IsEffectivelyEnabled);
        Assert.False(link.IsEffectivelyEnabled);
        Assert.Equal("Close the dialog in the app first.", ToolTip.GetTip(button));
        Assert.True(Link(view, "about searching").IsEffectivelyEnabled);

        rig.Host.SetDialogOpen(false);
        Run();
        Assert.True(button.IsEffectivelyEnabled);
        Assert.Equal(["view.command-palette"], rig.Host.Ran);
        Assert.Equal(["Library"], rig.Host.OpenedSettings);
    });

    [Fact]
    public Task ATopicLink_OpensAtItsHeading_AndAltLeftGoesBack() => InWindow((rig, window, view) =>
    {
        Click(Link(view, "about searching"));
        Run();
        Assert.Equal("search", rig.Model.Page?.Id);

        window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        Run();
        Assert.Equal("add-files", rig.Model.Page?.Id);
        window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.Alt);
        Run();
        Assert.Equal("search", rig.Model.Page?.Id);
    });

    [Fact]
    public Task Keyboard_SearchesOpensAResult_MarksTheWords_AndEscClearsThenCloses() => InWindow((rig, window, view) =>
    {
        var search = Find<TextBox>(view, "SearchBox");
        Assert.True(search.IsFocused);
        window.KeyTextInput("tram");
        Run();
        Press(window, PhysicalKey.ArrowDown);
        Press(window, PhysicalKey.Enter);

        Assert.Equal("search", rig.Model.Page?.Id);
        Assert.Contains(Runs(view), run => run.Text == "tram" && run.Background is not null);

        window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
        Run();
        Assert.True(search.IsFocused);
        Press(window, PhysicalKey.Escape);
        Assert.Equal(string.Empty, rig.Model.SearchText);
        Assert.DoesNotContain(Runs(view), run => run.Background is not null);
        Assert.True(window.IsVisible);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Run();
        Assert.False(window.IsVisible);
    });

    [Fact]
    public Task OpeningAtAHeading_BeforeTheWindowExists_ScrollsThereAndFocusesTheTitle() => InWindow(
        (rig, window, view) =>
        {
            var scroller = Find<ScrollViewer>(view, "Scroller");
            Assert.True(scroller.Offset.Y > 0);
            Assert.False(Find<TextBox>(view, "SearchBox").IsFocused);
        },
        anchor: "remove-folder",
        height: 240);

    [Fact]
    public Task Keyboard_ArrowsMoveThroughTheList_AndEnterOpens() => InWindow((rig, window, view) =>
    {
        Press(window, PhysicalKey.ArrowDown);
        Press(window, PhysicalKey.ArrowDown);

        Assert.Equal("libraries", rig.Model.SelectedNode?.TopicId);
        Assert.Equal("add-files", rig.Model.Page?.Id);
        Press(window, PhysicalKey.Enter);
        Assert.Equal("libraries", rig.Model.Page?.Id);
    });

    [Fact]
    public Task ANarrowWindow_HidesTheList_UntilTopicsOrCtrlF() => InWindow((rig, window, view) =>
    {
        var list = Find<Border>(view, "ListPane");
        var topic = Find<DockPanel>(view, "TopicPane");
        var topics = Find<Button>(view, "TopicsButton");
        Assert.False(topics.IsVisible);

        window.Width = 500;
        Run();
        Assert.False(list.IsVisible);
        Assert.True(topics.IsVisible);

        Click(topics);
        Run();
        Assert.True(list.IsVisible);
        Assert.False(topic.IsVisible);
        Assert.True(list.Bounds.Width > 400);

        rig.Model.Open("search");
        Run();
        Assert.False(list.IsVisible);
        Assert.True(topic.IsVisible);

        window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
        Run();
        Assert.True(list.IsVisible);

        window.Width = 900;
        Run();
        Assert.True(list.IsVisible);
        Assert.True(topic.IsVisible);
        Assert.Equal(264, list.Bounds.Width);
    });

    [Fact]
    public Task CopyingASelection_PutsTheLabelsWhereTheButtonsStand() => InWindowAsync(async (rig, window, view) =>
    {
        var step = view.GetVisualDescendants().OfType<SelectableTextBlock>().First(text => Text(text).StartsWith("Drop files", StringComparison.Ordinal));
        step.SelectAll();
        step.Copy();
        Run();

        var copied = await window.Clipboard!.TryGetTextAsync();
        Assert.StartsWith("Drop files on the window. Open the palette with Command palette…", copied, StringComparison.Ordinal);
        Assert.EndsWith(rig.Commands["view.command-palette"].GestureText + ".", copied, StringComparison.Ordinal);
        Assert.DoesNotContain('￼', copied!);
    });

    [Fact]
    public void Readable_CountsTheControlsBeforeTheSelection() =>
        Assert.Equal("b and c", GuideTopicView.Readable("￼ and ￼", 1, ["a", "b", "c"]));

    private static string Text(SelectableTextBlock text) => text.Inlines?.Text ?? string.Empty;

    private static T Find<T>(Control root, string name)
        where T : Control => root.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static Button CommandButton(Control view, string label) => view.GetVisualDescendants().OfType<Button>()
        .First(button => button.Classes.Contains("GuideCommand") && button.Content is TextBlock text && text.Text!.StartsWith(label, StringComparison.Ordinal));

    private static HyperlinkButton Link(Control view, string text) => view.GetVisualDescendants().OfType<HyperlinkButton>()
        .First(link => link.Content is TextBlock content && content.Text == text);

    private static IEnumerable<string> KeyTags(Control view) => view.GetVisualDescendants().OfType<Border>()
        .Where(border => border.Classes.Contains("GuideKey") && border.IsVisible)
        .Select(border => ((TextBlock)border.Child!).Text!);

    private static IEnumerable<Run> Runs(Control view) => view.GetVisualDescendants().OfType<GuideTopicView>().Single()
        .GetVisualDescendants().OfType<SelectableTextBlock>().SelectMany(text => text.Inlines!.OfType<Run>());

    private static void Click(Button button)
    {
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        button.Command?.Execute(button.CommandParameter);
    }

    private static void Press(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Run();
    }

    private static void Run()
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static Task InWindow(Action<GuideRig, Window, GuideView> test, string? anchor = null, double height = 640) => InWindowAsync(
        (rig, window, view) =>
        {
            test(rig, window, view);
            return Task.CompletedTask;
        },
        anchor,
        height);

    private static async Task InWindowAsync(Func<GuideRig, Window, GuideView, Task> test, string? anchor = null, double height = 640)
    {
        await using var app = TestServices.Build(fullStack: true);
        await TestApp.RunAsync(async () =>
        {
            var rig = GuideRig.Create(app.Services.GetRequiredService<CommandRegistry>());
            _ = app.Services.GetRequiredService<Keymap>();
            rig.Model.Start("add-files", anchor, focusTitle: anchor is not null);
            var window = new GuideWindow { DataContext = rig.Model, RequestedThemeVariant = ThemeVariant.Light, Height = height };
            window.Show();
            Run();
            try
            {
                await test(rig, window, window.GetVisualDescendants().OfType<GuideView>().Single());
            }
            finally
            {
                window.Close();
            }
        });
    }
}
