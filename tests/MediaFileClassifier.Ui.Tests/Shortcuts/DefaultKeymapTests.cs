using Avalonia.Input;
using MediaFileClassifier.Ui.Duplicates;
using MediaFileClassifier.Ui.Import;
using MediaFileClassifier.Ui.Viewer;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Collections;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Rescan;
using MediaFileClassifier.Ui.Review;
using MediaFileClassifier.Ui.Search;
using MediaFileClassifier.Ui.Settings;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.Shortcuts;

namespace MediaFileClassifier.Ui.Tests.Shortcuts;

/// <summary>
/// The default keymap against the E16-S02 table (MFC-792): every shortcut of the MVP is bound to its command in
/// its scope.
/// </summary>
public sealed class DefaultKeymapTests
{
    private const KeyModifiers Ctrl = KeyModifiers.Control;
    private const KeyModifiers CtrlShift = KeyModifiers.Control | KeyModifiers.Shift;
    private const KeyModifiers CtrlAlt = KeyModifiers.Control | KeyModifiers.Alt;

    private static readonly (string CommandId, string Scope, PhysicalKey Key, KeyModifiers Modifiers)[] Rows =
    [
        // Review pending items (E08-S01-T04).
        (MediaFileClassifier.Ui.Review.ReviewCommands.ReviewPending, ShortcutScopes.Global, PhysicalKey.R, Ctrl | KeyModifiers.Alt),

        // Single review (E08-S02-T02).
        (ViewerCommands.Open, ShortcutScopes.Global, PhysicalKey.F11, KeyModifiers.None),
        (DuplicateCommands.Zoom, ShortcutScopes.Duplicates, PhysicalKey.Z, KeyModifiers.None),
        (DuplicateCommands.NotDuplicates, ShortcutScopes.Duplicates, PhysicalKey.I, KeyModifiers.None),
        (ReportCommands.Merge, ShortcutScopes.ImportReport, PhysicalKey.M, KeyModifiers.None),
        (ReportCommands.Skip, ShortcutScopes.ImportReport, PhysicalKey.S, KeyModifiers.None),
        (ViewerCommands.ToggleFullScreen, ShortcutScopes.FullScreenViewer, PhysicalKey.F11, KeyModifiers.None),
        (ViewerCommands.Close, ShortcutScopes.FullScreenViewer, PhysicalKey.Escape, KeyModifiers.None),
        (ViewerCommands.Play, ShortcutScopes.FullScreenViewer, PhysicalKey.Space, KeyModifiers.None),
        (ViewerCommands.Mute, ShortcutScopes.FullScreenViewer, PhysicalKey.M, KeyModifiers.None),
        (ViewerCommands.Slideshow, ShortcutScopes.FullScreenViewer, PhysicalKey.S, KeyModifiers.None),
        (ViewerCommands.PreviousFrame, ShortcutScopes.FullScreenViewer, PhysicalKey.Comma, KeyModifiers.None),
        (ViewerCommands.NextFrame, ShortcutScopes.FullScreenViewer, PhysicalKey.Period, KeyModifiers.None),
        (ViewerCommands.SkipBack, ShortcutScopes.FullScreenViewer, PhysicalKey.ArrowLeft, Ctrl),
        (ViewerCommands.SkipForward, ShortcutScopes.FullScreenViewer, PhysicalKey.ArrowRight, Ctrl),
        (ViewerCommands.Previous, ShortcutScopes.FullScreenViewer, PhysicalKey.ArrowLeft, KeyModifiers.None),
        (ViewerCommands.Previous, ShortcutScopes.FullScreenViewer, PhysicalKey.PageUp, KeyModifiers.None),
        (ViewerCommands.Next, ShortcutScopes.FullScreenViewer, PhysicalKey.ArrowRight, KeyModifiers.None),
        (ViewerCommands.Next, ShortcutScopes.FullScreenViewer, PhysicalKey.PageDown, KeyModifiers.None),
        (ViewerCommands.First, ShortcutScopes.FullScreenViewer, PhysicalKey.Home, KeyModifiers.None),
        (ViewerCommands.Last, ShortcutScopes.FullScreenViewer, PhysicalKey.End, KeyModifiers.None),
        (ViewerCommands.ZoomIn, ShortcutScopes.FullScreenViewer, PhysicalKey.Equal, KeyModifiers.None),
        (ViewerCommands.ZoomIn, ShortcutScopes.FullScreenViewer, PhysicalKey.Equal, KeyModifiers.Shift),
        (ViewerCommands.ZoomIn, ShortcutScopes.FullScreenViewer, PhysicalKey.NumPadAdd, KeyModifiers.None),
        (ViewerCommands.ZoomOut, ShortcutScopes.FullScreenViewer, PhysicalKey.Minus, KeyModifiers.None),
        (ViewerCommands.ZoomOut, ShortcutScopes.FullScreenViewer, PhysicalKey.NumPadSubtract, KeyModifiers.None),
        (ViewerCommands.Fit, ShortcutScopes.FullScreenViewer, PhysicalKey.Digit0, KeyModifiers.None),
        (ViewerCommands.Fit, ShortcutScopes.FullScreenViewer, PhysicalKey.NumPad0, KeyModifiers.None),
        (ViewerCommands.ActualSize, ShortcutScopes.FullScreenViewer, PhysicalKey.Digit1, KeyModifiers.None),
        (ViewerCommands.ActualSize, ShortcutScopes.FullScreenViewer, PhysicalKey.NumPad1, KeyModifiers.None),
        (ViewerCommands.MoveLeft, ShortcutScopes.FullScreenViewer, PhysicalKey.ArrowLeft, KeyModifiers.Shift),
        (ViewerCommands.MoveRight, ShortcutScopes.FullScreenViewer, PhysicalKey.ArrowRight, KeyModifiers.Shift),
        (ViewerCommands.MoveUp, ShortcutScopes.FullScreenViewer, PhysicalKey.ArrowUp, KeyModifiers.Shift),
        (ViewerCommands.MoveDown, ShortcutScopes.FullScreenViewer, PhysicalKey.ArrowDown, KeyModifiers.Shift),
        (ViewerCommands.Metadata, ShortcutScopes.FullScreenViewer, PhysicalKey.I, KeyModifiers.None),
        (ViewerCommands.Favorite, ShortcutScopes.FullScreenViewer, PhysicalKey.F, KeyModifiers.None),
        (ViewerCommands.Favorite, ShortcutScopes.FullScreenViewer, PhysicalKey.D, Ctrl),
        (ViewerCommands.OpenDefaultApp, ShortcutScopes.FullScreenViewer, PhysicalKey.O, Ctrl),
        (ViewerCommands.OpenPlayer, ShortcutScopes.FullScreenViewer, PhysicalKey.O, CtrlAlt),
        (SingleReviewCommands.Accept, ShortcutScopes.Review, PhysicalKey.A, KeyModifiers.None),
        (SingleReviewCommands.Edit, ShortcutScopes.Review, PhysicalKey.E, KeyModifiers.None),
        (SingleReviewCommands.Skip, ShortcutScopes.Review, PhysicalKey.S, KeyModifiers.None),
        (SingleReviewCommands.Skip, ShortcutScopes.Review, PhysicalKey.ArrowRight, KeyModifiers.None),
        (SingleReviewCommands.Reject, ShortcutScopes.Review, PhysicalKey.X, KeyModifiers.None),
        (SingleReviewCommands.Previous, ShortcutScopes.Review, PhysicalKey.ArrowLeft, KeyModifiers.None),
        (SingleReviewCommands.Reanalyze, ShortcutScopes.Review, PhysicalKey.R, KeyModifiers.None),
        (SingleReviewCommands.Undo, ShortcutScopes.Review, PhysicalKey.Z, Ctrl),
        (SingleReviewCommands.Leave, ShortcutScopes.Review, PhysicalKey.Escape, KeyModifiers.None),
        (SingleReviewCommands.Grid, ShortcutScopes.Review, PhysicalKey.G, KeyModifiers.None),
        (SingleReviewCommands.Save, ShortcutScopes.Review, PhysicalKey.Enter, Ctrl),
        (SingleReviewCommands.ToggleZoom, ShortcutScopes.Review, PhysicalKey.Z, KeyModifiers.None),
        (SingleReviewCommands.Play, ShortcutScopes.Review, PhysicalKey.Space, KeyModifiers.None),

        // Focus search, Refresh results / rescan library.
        (SearchCommands.FocusSearch, ShortcutScopes.Global, PhysicalKey.F, Ctrl),
        (SearchCommands.FocusSearch, ShortcutScopes.Global, PhysicalKey.Slash, KeyModifiers.None),
        (SearchCommands.RefreshResults, ShortcutScopes.Global, PhysicalKey.F5, KeyModifiers.None),
        (RescanCommands.Rescan, ShortcutScopes.Global, PhysicalKey.F5, Ctrl),

        // Edit metadata, save and cancel, undo.
        (MetadataEditorCommands.Edit, ShortcutScopes.Global, PhysicalKey.F2, KeyModifiers.None),
        (MetadataEditorCommands.Edit, ShortcutScopes.Browser, PhysicalKey.E, KeyModifiers.None),
        (MetadataEditorCommands.Edit, ShortcutScopes.Viewer, PhysicalKey.E, KeyModifiers.None),
        (MetadataEditorCommands.Save, ShortcutScopes.Editor, PhysicalKey.S, Ctrl),
        (MetadataEditorCommands.Cancel, ShortcutScopes.Editor, PhysicalKey.Escape, KeyModifiers.None),
        (MetadataEditorCommands.UndoBulkShortcut, ShortcutScopes.Global, PhysicalKey.Z, Ctrl),

        // Next and previous item, open, delete.
        (BrowserCommands.PreviousItem, ShortcutScopes.Viewer, PhysicalKey.ArrowLeft, KeyModifiers.None),
        (BrowserCommands.NextItem, ShortcutScopes.Viewer, PhysicalKey.ArrowRight, KeyModifiers.None),
        (BrowserCommands.OpenItem, ShortcutScopes.Browser, PhysicalKey.Enter, KeyModifiers.None),
        (ItemCommands.OpenInDefaultApp, ShortcutScopes.Viewer, PhysicalKey.Enter, KeyModifiers.None),
        (ItemCommands.OpenInDefaultApp, ShortcutScopes.Global, PhysicalKey.O, Ctrl),
        (ItemCommands.OpenInPlayer, ShortcutScopes.Global, PhysicalKey.O, CtrlAlt),
        (RemoveItemsCommands.Remove, ShortcutScopes.Browser, PhysicalKey.Delete, KeyModifiers.None),
        (CollectionCommands.Rename, ShortcutScopes.Navigation, PhysicalKey.F2, KeyModifiers.None),
        (CollectionCommands.Delete, ShortcutScopes.Navigation, PhysicalKey.Delete, KeyModifiers.None),
        (CollectionItemCommands.MoveEarlier, ShortcutScopes.Browser, PhysicalKey.ArrowLeft, KeyModifiers.Alt),
        (CollectionItemCommands.MoveEarlier, ShortcutScopes.Browser, PhysicalKey.ArrowUp, KeyModifiers.Alt),
        (CollectionItemCommands.MoveLater, ShortcutScopes.Browser, PhysicalKey.ArrowRight, KeyModifiers.Alt),
        (CollectionItemCommands.MoveLater, ShortcutScopes.Browser, PhysicalKey.ArrowDown, KeyModifiers.Alt),
        (CollectionMembership.UndoCommandId, ShortcutScopes.Browser, PhysicalKey.Z, Ctrl),

        // Favorite, find similar, select all.
        (FavoriteCommands.Favorite, ShortcutScopes.Browser, PhysicalKey.F, KeyModifiers.None),
        (FavoriteCommands.Favorite, ShortcutScopes.Viewer, PhysicalKey.F, KeyModifiers.None),
        (FavoriteCommands.Favorite, ShortcutScopes.Browser, PhysicalKey.D, Ctrl),
        (FavoriteCommands.Favorite, ShortcutScopes.Viewer, PhysicalKey.D, Ctrl),
        (FindSimilarCommands.FindSimilar, ShortcutScopes.Browser, PhysicalKey.F, CtrlShift),
        (BrowserCommands.SelectAll, ShortcutScopes.Browser, PhysicalKey.A, Ctrl),

        // Reveal, copy path.
        (ItemCommands.Reveal, ShortcutScopes.Browser, PhysicalKey.R, CtrlShift),
        (ItemCommands.CopyPath, ShortcutScopes.Browser, PhysicalKey.C, CtrlShift),

        // Panels, thumbnail size, library, settings, reference.
        (ShellCommands.ToggleNavigation, ShortcutScopes.Global, PhysicalKey.Digit1, Ctrl),
        (ShellCommands.ToggleDetails, ShortcutScopes.Global, PhysicalKey.Digit2, Ctrl),
        (BrowserCommands.LargerThumbnails, ShortcutScopes.Browser, PhysicalKey.Equal, KeyModifiers.None),
        (BrowserCommands.SmallerThumbnails, ShortcutScopes.Browser, PhysicalKey.Minus, KeyModifiers.None),
        (LibraryCommands.AddFolder, ShortcutScopes.Global, PhysicalKey.O, CtrlShift),
        (LibraryCommands.ImportFiles, ShortcutScopes.Global, PhysicalKey.I, CtrlShift),
        (SettingsCommands.OpenSettings, ShortcutScopes.Global, PhysicalKey.Comma, Ctrl),
        (MediaFileClassifier.Ui.Notifications.NotificationCommands.Toggle, ShortcutScopes.Global, PhysicalKey.N, KeyModifiers.Control | KeyModifiers.Shift),
        (MediaFileClassifier.Ui.Commands.Palette.PaletteCommands.Open, ShortcutScopes.Global, PhysicalKey.K, Ctrl),
        (ShortcutCommands.ShowReference, ShortcutScopes.Global, PhysicalKey.F1, KeyModifiers.None),
        (ShortcutCommands.ShowReference, ShortcutScopes.Global, PhysicalKey.Slash, KeyModifiers.Shift),
    ];

    public static TheoryData<string, string, PhysicalKey, KeyModifiers> Table => [.. Rows.Select(row => (row.CommandId, row.Scope, row.Key, row.Modifiers))];

    [Theory]
    [MemberData(nameof(Table))]
    public void EveryShortcutOfTheTable_RunsItsCommandInItsScope(string commandId, string scope, PhysicalKey key, KeyModifiers modifiers)
    {
        var keymap = new Keymap(KeymapTests.Registry([.. DefaultKeymap.Bindings.Select(binding => binding.CommandId).Distinct()]));

        Assert.Equal(commandId, keymap.Find(new KeyChord(key, modifiers), [scope])?.Id);
    }

    [Fact]
    public void TheKeymap_HasEveryRowOfTheTable_AndNothingElseButThePanelCollapseAndSelectNoneKeys()
    {
        var table = Rows.Select(row => (row.CommandId, row.Scope, new KeyChord(row.Key, row.Modifiers))).ToHashSet();
        var bound = DefaultKeymap.Bindings.Select(binding => (binding.CommandId, binding.Scope, binding.Chord)).ToHashSet();

        Assert.Empty(table.Except(bound));
        Assert.All(
            bound.Except(table),
            binding => Assert.Contains(binding.CommandId, new[] { ShellCommands.CollapseNavigation, ShellCommands.CollapseDetails, BrowserCommands.SelectNone }));
    }

    [Theory]
    [InlineData(PhysicalKey.Slash, KeyModifiers.None, true)]
    [InlineData(PhysicalKey.F, KeyModifiers.None, true)]
    [InlineData(PhysicalKey.E, KeyModifiers.None, true)]
    [InlineData(PhysicalKey.F5, KeyModifiers.None, false)]
    [InlineData(PhysicalKey.F, KeyModifiers.Control, false)]
    [InlineData(PhysicalKey.F5, KeyModifiers.Control, false)]
    public void SingleKeyShortcuts_AreLeftToATextField_ButFunctionKeysAndCtrlChordsStillRun(PhysicalKey key, KeyModifiers modifiers, bool reserved)
        => Assert.Equal(reserved, TextInputRules.IsReservedForText(new KeyChord(key, modifiers)));

    [Fact]
    public void NoDefault_UsesAWindowsSystemShortcut()
    {
        // Chords that Windows or the input method takes before the app: no default may use them (MFC-794).
        KeyChord[] reserved =
        [
            new(PhysicalKey.F4, KeyModifiers.Alt),
            new(PhysicalKey.Tab, KeyModifiers.Alt),
            new(PhysicalKey.Escape, KeyModifiers.Alt),
            new(PhysicalKey.Space, KeyModifiers.Alt),
            new(PhysicalKey.Escape, KeyModifiers.Control),
            new(PhysicalKey.Escape, CtrlShift),
            new(PhysicalKey.Space, Ctrl),
            new(PhysicalKey.F10, KeyModifiers.None),
            new(PhysicalKey.F10, KeyModifiers.Shift),
            new(PhysicalKey.Tab, Ctrl),
            new(PhysicalKey.Delete, Ctrl | KeyModifiers.Alt),
        ];

        Assert.DoesNotContain(DefaultKeymap.Bindings, binding => reserved.Contains(binding.Chord) || (binding.Chord.Modifiers & KeyModifiers.Meta) != 0);
    }
}
