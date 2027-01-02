using Avalonia.Input;
using MediaFileClassifier.Ui.Viewer;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Shortcuts;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.Theming;
using MediaFileClassifier.Testing.Settings;

namespace MediaFileClassifier.Ui.Tests.Shortcuts;

/// <summary>
/// Tests for the keymap (E16-S01-T01).
/// </summary>
public sealed class KeymapTests
{
    private static readonly KeyChord KeyA = new(PhysicalKey.A);

    [Fact]
    public void DefaultKeymap_HasNoConflictsOrUnknownCommands()
    {
        var localizer = TestLocalizer.EnUs();
        var registry = new CommandRegistry(
            [
                new ShellCommands(new ShellLayout(), new ThemeService(new InMemorySettingsStore()), localizer, new FakeAppPaths(), new FakeFolderLauncher()),
                new ShortcutCommands(new ShortcutReferenceState()),
                new MediaFileClassifier.Ui.Commands.Palette.PaletteCommands(new MediaFileClassifier.Ui.Commands.Palette.CommandPaletteState()),
                new MediaFileClassifier.Ui.Notifications.NotificationCommands(new MediaFileClassifier.Ui.Notifications.NotificationPanelState()),
                new MediaFileClassifier.Ui.Review.SingleReviewCommands(new Lazy<MediaFileClassifier.Ui.ViewModels.Review.SingleReviewViewModel>(() => throw new InvalidOperationException("No Single review in this test."))),
                new MediaFileClassifier.Ui.Duplicates.DuplicateCommands(new Lazy<MediaFileClassifier.Ui.ViewModels.Duplicates.DuplicatesViewModel>(() => throw new InvalidOperationException("No Duplicates view in this test."))),
                new MediaFileClassifier.Ui.Import.ReportCommands(new Lazy<MediaFileClassifier.Ui.ViewModels.Import.ImportReportViewModel>(() => throw new InvalidOperationException("No report in this test."))),
                new Contributor(new AppCommand(MediaFileClassifier.Ui.Settings.SettingsCommands.OpenSettings, CommandGroups.Tools, 100, "Command_Settings", () => Task.CompletedTask)),
                new Contributor(new AppCommand(MediaFileClassifier.Ui.Libraries.LibraryCommands.AddFolder, CommandGroups.Library, 115, "Command_AddFolder", () => Task.CompletedTask)),
                new Contributor(new AppCommand(MediaFileClassifier.Ui.Libraries.LibraryCommands.ImportFiles, CommandGroups.Library, 116, "Command_ImportFiles", () => Task.CompletedTask)),
                new Contributor(new AppCommand(MediaFileClassifier.Ui.Review.ReviewCommands.ReviewPending, CommandGroups.Library, 130, "Command_ReviewPending", () => Task.CompletedTask)),
                new Contributor(new AppCommand(MediaFileClassifier.Ui.Rescan.RescanCommands.Rescan, CommandGroups.Library, 125, "Command_Rescan", () => Task.CompletedTask)),
                new Contributor(new AppCommand(MediaFileClassifier.Ui.Search.SearchCommands.FocusSearch, CommandGroups.Edit, 200, "Command_FocusSearch", () => Task.CompletedTask)),
                new Contributor(new AppCommand(MediaFileClassifier.Ui.Search.SearchCommands.RefreshResults, CommandGroups.View, 340, "Command_RefreshResults", () => Task.CompletedTask)),
                new Contributor(new AppCommand(FavoriteCommands.Favorite, CommandGroups.Item, 100, "Command_Favorite", () => Task.CompletedTask)),
                new Contributor(new AppCommand(MediaFileClassifier.Ui.Collections.CollectionCommands.Rename, CommandGroups.ShortcutOnly, 21, "Collections_Rename", () => Task.CompletedTask)),
                new Contributor(new AppCommand(MediaFileClassifier.Ui.Collections.CollectionCommands.Delete, CommandGroups.ShortcutOnly, 22, "Collections_Delete", () => Task.CompletedTask)),
                new Contributor(new AppCommand(MediaFileClassifier.Ui.Collections.CollectionItemCommands.MoveEarlier, CommandGroups.ShortcutOnly, 24, "Command_MoveEarlier", () => Task.CompletedTask)),
                new Contributor(new AppCommand(MediaFileClassifier.Ui.Collections.CollectionItemCommands.MoveLater, CommandGroups.ShortcutOnly, 25, "Command_MoveLater", () => Task.CompletedTask)),
                new Contributor(new AppCommand(MediaFileClassifier.Ui.Collections.CollectionMembership.UndoCommandId, CommandGroups.ShortcutOnly, 23, "Collections_Undo", () => Task.CompletedTask)),
                new Contributor(new AppCommand(RemoveItemsCommands.Remove, CommandGroups.Item, 950, "Command_RemoveFromLibrary", () => Task.CompletedTask)),
                new Contributor(new AppCommand(MediaFileClassifier.Ui.Search.FindSimilarCommands.FindSimilar, CommandGroups.Item, 300, "Command_FindSimilar", () => Task.CompletedTask)),
                new MetadataEditorCommands(new SelectionModel(() => throw new InvalidOperationException("No results in this test.")), () => throw new InvalidOperationException("No panel in this test.")),
                new BrowserCommands(() => throw new InvalidOperationException("No grid in this test."), new SelectionModel(() => throw new InvalidOperationException("No results in this test."))),
                new ViewerCommands(
                    new SelectionModel(() => throw new InvalidOperationException("No results in this test.")),
                    new ShellRegions(),
                    localizer,
                    () => throw new InvalidOperationException("No viewer in this test."),
                    () => throw new InvalidOperationException("No opener in this test.")),
                new ItemCommands(
                    new SelectionModel(() => throw new InvalidOperationException("No results in this test.")),
                    null!,
                    new FakePlatformServices(),
                    null!,
                    localizer),
            ],
            localizer,
            new FakeCapabilityGate());

        Assert.Empty(Keymap.FindProblems(DefaultKeymap.Bindings, registry));
    }

    [Fact]
    public void FindProblems_ReportsTheSameKeysTwiceInAScope_AndUnknownCommands()
    {
        var registry = Registry("one", "two");

        var problems = Keymap.FindProblems(
            [
                new("one", ShortcutScopes.Browser, KeyA),
                new("two", ShortcutScopes.Browser, KeyA),
                new("two", ShortcutScopes.Viewer, KeyA),
                new("missing", ShortcutScopes.Global, new KeyChord(PhysicalKey.F9)),
            ],
            registry);

        Assert.Equal(2, problems.Count);
        Assert.Contains("one, two", problems[0], StringComparison.Ordinal);
        Assert.Contains("missing", problems[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Find_TriesTheInnermostScopeFirst_ThenGlobal()
    {
        var registry = Registry("accept", "open", "favorite");
        var keymap = new Keymap(registry,
        [
            new("accept", ShortcutScopes.Review, KeyA),
            new("open", ShortcutScopes.Browser, KeyA),
            new("favorite", ShortcutScopes.Global, KeyA),
        ]);

        Assert.Equal("accept", keymap.Find(KeyA, [ShortcutScopes.Review, ShortcutScopes.Browser])?.Id);
        Assert.Equal("open", keymap.Find(KeyA, [ShortcutScopes.Browser])?.Id);
        Assert.Equal("favorite", keymap.Find(KeyA, [ShortcutScopes.Viewer])?.Id);
        Assert.Equal("favorite", keymap.Find(KeyA, [])?.Id);
        Assert.Null(keymap.Find(new KeyChord(PhysicalKey.A, KeyModifiers.Control), []));
    }

    [Fact]
    public void Keymap_GivesCommandsTheirFirstShortcut_AndSkipsUnregisteredCommands()
    {
        var registry = Registry("help");
        var keymap = new Keymap(registry,
        [
            new("help", ShortcutScopes.Global, new KeyChord(PhysicalKey.F1)),
            new("help", ShortcutScopes.Global, new KeyChord(PhysicalKey.Slash, KeyModifiers.Shift)),
            new("not-on-this-platform", ShortcutScopes.Global, new KeyChord(PhysicalKey.F2)),
        ]);

        Assert.Equal(new KeyGesture(Key.F1), registry["help"].Gesture);
        Assert.Equal($"{registry["help"].PlainLabel} (F1)", registry["help"].ToolTip);
        Assert.Equal(2, keymap.Bindings.Count);
        Assert.Null(keymap.Find(new KeyChord(PhysicalKey.F2), []));
    }

    [Fact]
    public void Find_LetsTheKeyFallThrough_WhenTheInnerCommandDoesntApply()
    {
        var applies = false;
        var localizer = TestLocalizer.EnUs();
        var registry = new CommandRegistry(
            [new Contributor(
                new AppCommand("inner", CommandGroups.Help, 0, "inner", () => { }) { AppliesTo = () => applies },
                new AppCommand("outer", CommandGroups.Help, 1, "outer", () => { }))],
            localizer,
            new FakeCapabilityGate());
        var keymap = new Keymap(registry, [new("inner", ShortcutScopes.Navigation, KeyA), new("outer", ShortcutScopes.Global, KeyA)]);

        Assert.Equal("outer", keymap.Find(KeyA, [ShortcutScopes.Navigation])?.Id);
        applies = true;
        Assert.Equal("inner", keymap.Find(KeyA, [ShortcutScopes.Navigation])?.Id);
    }

    [Fact]
    public void Find_SkipsHiddenCommands()
    {
        var localizer = TestLocalizer.EnUs();
        var registry = new CommandRegistry(
            [new Contributor(new AppCommand("hidden", CommandGroups.Help, 0, "hidden", () => { }) { IsVisible = false })],
            localizer,
            new FakeCapabilityGate());
        var keymap = new Keymap(registry, [new("hidden", ShortcutScopes.Global, KeyA)]);

        Assert.Null(keymap.Find(KeyA, []));
    }

    [Fact]
    public void Chords_ArePhysicalKeys_WrittenAsOnAUsKeyboard()
    {
        Assert.Equal("Ctrl+Shift+1", new KeyChord(PhysicalKey.Digit1, KeyModifiers.Control | KeyModifiers.Shift).ToString());
        Assert.Equal("Ctrl+F", new KeyChord(PhysicalKey.F, KeyModifiers.Control).ToString());
    }

    internal static CommandRegistry Registry(params string[] ids)
        => new(
            [new Contributor([.. ids.Select(id => new AppCommand(id, CommandGroups.Help, 0, id, () => { }))])],
            TestLocalizer.EnUs(),
            new FakeCapabilityGate());

    private sealed class Contributor(params AppCommand[] commands) : ICommandContributor
    {
        public void Register(CommandRegistry registry)
        {
            foreach (var command in commands)
            {
                registry.Add(command);
            }
        }
    }
}
