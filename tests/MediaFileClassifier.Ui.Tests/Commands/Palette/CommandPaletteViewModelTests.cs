using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Commands.Palette;

namespace MediaFileClassifier.Ui.Tests.Commands.Palette;

/// <summary>
/// Tests for the command palette's list, choice and second step (E13-S09), with commands of its own.
/// </summary>
public sealed class CommandPaletteViewModelTests
{
    private readonly CommandPaletteState state = new();
    private readonly InMemorySettingsStore settings = new();
    private readonly CommandRegistry registry;
    private readonly CommandPaletteViewModel palette;
    private readonly List<string> ran = [];
    private bool applies = true;

    public CommandPaletteViewModelTests()
    {
        var localizer = TestLocalizer.EnUs();
        registry = new CommandRegistry([], localizer, new FakeCapabilityGate());
        palette = new CommandPaletteViewModel(state, registry, localizer, settings);
        palette.Chosen += run =>
        {
            state.IsOpen = false;
            run();
        };
    }

    [Fact]
    public void Opening_ShowsRecentlyUsedAndWhatCanRun_UnderItsMenu()
    {
        Add("library.one", "Command_Exit");
        Add("library.two", "App_Title", applies: () => false);

        state.IsOpen = true;

        Assert.Equal(["Library", "Exit"], palette.Rows.Select(Text));
        Assert.Equal(1, palette.Highlighted);
    }

    [Fact]
    public void Running_ClosesAndRemembersTheLastFive_NewestFirst()
    {
        string[] keys = ["Command_Exit", "App_Title", "Command_ThemeDark", "Command_ThemeLight", "Command_ResetLayout", "Command_OpenLogFolder"];
        for (var i = 0; i < keys.Length; i++)
        {
            Add($"library.{i}", keys[i], order: i);
        }

        for (var i = 0; i < keys.Length; i++)
        {
            state.IsOpen = true;
            palette.Choose(IndexOf(registry[$"library.{i}"]));
        }

        Assert.False(state.IsOpen);
        Assert.Equal(6, ran.Count);
        state.IsOpen = true;
        var recent = palette.Rows.Skip(1).TakeWhile(row => row is PaletteEntry).Cast<PaletteEntry>().ToList();
        Assert.Equal("Recently used", Text(palette.Rows[0]));
        Assert.Equal(Enumerable.Range(1, 5).Reverse().Select(i => palette.LabelOf(registry[$"library.{i}"])), recent.Select(row => row.Label));
    }

    [Fact]
    public void UnknownRecentIds_AreIgnored()
    {
        settings.SetValue(CommandPaletteViewModel.Recent, "gone.command library.one");
        Add("library.one", "Command_Exit");

        state.IsOpen = true;

        Assert.Equal(["Recently used", "Exit", "Library", "Exit"], palette.Rows.Select(Text));
    }

    [Fact]
    public void Typing_PutsUnavailableMatchesLast_WithTheReason_AndTheyDoNotRun()
    {
        Add("library.off", "Command_ThemeDark", applies: () => false);
        Add("library.on", "Command_ThemeLight", order: 2);

        state.IsOpen = true;
        palette.Query = "theme";

        // Both menu labels hold the word or neither does; either way the unavailable one is last.
        palette.Query = "a";
        var entries = palette.Rows.Cast<PaletteEntry>().ToList();
        Assert.True(entries[0].IsAvailable);
        Assert.False(entries[^1].IsAvailable);
        Assert.Equal("Not available for the current selection or state.", entries[^1].Reason);

        palette.Choose(palette.Rows.Count - 1);
        Assert.Empty(ran);
        Assert.True(state.IsOpen);
        Assert.Contains("unavailable, Not available for the current selection or state.", palette.Announced, StringComparison.Ordinal);
    }

    [Fact]
    public void ACommandThatStoppedApplying_TurnsGrey_AndThePaletteStays()
    {
        Add("library.one", "Command_Exit", applies: () => applies);
        state.IsOpen = true;

        applies = false;
        palette.Choose();

        Assert.Empty(ran);
        Assert.True(state.IsOpen);
        Assert.False(((PaletteEntry)palette.Rows[palette.Highlighted]).IsAvailable);
    }

    [Fact]
    public void NoMatch_SaysSo()
    {
        Add("library.one", "Command_Exit");
        state.IsOpen = true;

        palette.Query = "zzz";

        Assert.Empty(palette.Rows);
        Assert.Equal("No commands found", palette.Message);
        Assert.Equal("Try another word.", palette.Hint);
    }

    [Fact]
    public void Move_WrapsAround_AndAPageStopsAtTheEnd()
    {
        Add("library.one", "Command_Exit");
        Add("library.two", "App_Title", order: 2);
        state.IsOpen = true;

        palette.Move(-1);
        Assert.Equal(2, palette.Highlighted);
        palette.Move(1);
        Assert.Equal(1, palette.Highlighted);
        palette.Move(10, wrap: false);
        Assert.Equal(2, palette.Highlighted);
    }

    [Fact]
    public void ShortcutOnlyCommands_NeedAPaletteLabel_AndHiddenOnesAreNotListed()
    {
        registry.Add(new AppCommand("edit.toast", CommandGroups.ShortcutOnly, 1, "Collections_Undo", () => { }));
        registry.Add(new AppCommand("edit.named", CommandGroups.ShortcutOnly, 2, "Collections_Delete", () => { })
        {
            PaletteLabelKey = "Palette_DeleteCollection",
            PaletteGroupKey = "Palette_Collections",
        });
        registry.Add(new AppCommand("edit.hidden", CommandGroups.Edit, 3, "Command_Exit", () => { }) { ShownWhen = () => false });

        state.IsOpen = true;

        Assert.Equal(["Collections", "Delete collection…"], palette.Rows.Select(Text));
    }

    [Fact]
    public void ASubmenu_IsASecondStep_FilteredAndRunFromThere()
    {
        var owner = registry.Add(new AppCommand("item.add", CommandGroups.Item, 1, "Command_Exit", () => { })
        {
            SubmenuLoader = _ => Task.FromResult<IReadOnlyList<IMenuEntry>>(
                [new MenuAction("Games", () => Record("games")), new MenuSeparator(), new MenuAction("Memes", () => Record("memes"))]),
        });
        state.IsOpen = true;

        palette.Choose();

        Assert.True(palette.IsSecondStep);
        Assert.Equal("Exit", palette.StepTitle);
        Assert.Equal(["Games", "Memes"], palette.Rows.Select(Text));

        palette.Query = "mem";
        palette.Choose();

        Assert.Equal(["memes"], ran);
        Assert.False(state.IsOpen);
        Assert.Equal(owner.Id, settings.Get(CommandPaletteViewModel.Recent));
    }

    [Fact]
    public void Back_ReturnsFromTheSecondStep_ThenCloses()
    {
        Add("library.one", "App_Title");
        registry.Add(new AppCommand("item.add", CommandGroups.Item, 1, "Command_Exit", () => { })
        {
            SubmenuLoader = _ => Task.FromResult<IReadOnlyList<IMenuEntry>>([]),
        });
        state.IsOpen = true;
        palette.Choose(IndexOf(registry["item.add"]));

        palette.Back();

        Assert.False(palette.IsSecondStep);
        Assert.Equal(IndexOf(registry["item.add"]), palette.Highlighted);
        palette.Back();
        Assert.False(state.IsOpen);
    }

    [Fact]
    public async Task ASubmenuThatFails_CanBeTriedAgain()
    {
        var fail = true;
        registry.Add(new AppCommand("item.add", CommandGroups.Item, 1, "Command_Exit", () => { })
        {
            SubmenuLoader = _ => fail
                ? Task.FromException<IReadOnlyList<IMenuEntry>>(new IOException("broken"))
                : Task.FromResult<IReadOnlyList<IMenuEntry>>([new MenuAction("Games", () => Record("games"))]),
        });

        state.IsOpen = true;
        palette.Choose();

        await TestWait.UntilAsync(() => palette.CanRetry, () => palette.Message ?? "no message");
        Assert.Equal("Couldn't load the list.", palette.Message);

        fail = false;
        palette.Retry();

        Assert.Equal(["Games"], palette.Rows.Select(Text));
        Assert.Null(palette.Message);
    }

    private static string Text(PaletteRow row) => row switch
    {
        PaletteHeading heading => heading.Title,
        PaletteEntry entry => entry.Label,
        _ => string.Empty,
    };

    private Task Record(string what)
    {
        ran.Add(what);
        return Task.CompletedTask;
    }

    private void Add(string id, string labelKey, int order = 1, Func<bool>? applies = null)
        => registry.Add(new AppCommand(id, CommandGroups.Library, order, labelKey, () => ran.Add(id)) { AppliesTo = applies });

    private int IndexOf(AppCommand command)
    {
        var label = palette.LabelOf(command);
        return palette.Rows.Select(Text).ToList().LastIndexOf(label);
    }
}
