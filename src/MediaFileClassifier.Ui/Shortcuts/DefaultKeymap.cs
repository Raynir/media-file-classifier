using MediaFileClassifier.Ui.Duplicates;
using MediaFileClassifier.Ui.Import;
using MediaFileClassifier.Ui.Commands.Palette;
using MediaFileClassifier.Ui.Viewer;
using Avalonia.Input;
using MediaFileClassifier.Ui.Browser;
using MediaFileClassifier.Ui.Collections;
using MediaFileClassifier.Ui.Details;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Notifications;
using MediaFileClassifier.Ui.Rescan;
using MediaFileClassifier.Ui.Review;
using MediaFileClassifier.Ui.Search;
using MediaFileClassifier.Ui.Settings;
using MediaFileClassifier.Ui.Shell;

namespace MediaFileClassifier.Ui.Shortcuts;

/// <summary>
/// The default keymap (E16-S01): every shortcut of the app, in one place. It follows the E16-S02 table, and
/// each Story that adds a command adds its row here (D034). Keys are physical keys (D049): name them after
/// their position on a US keyboard.
/// </summary>
public static class DefaultKeymap
{
    /// <summary>
    /// Gets the default bindings. A command with several bindings shows the first in menus and tooltips.
    /// </summary>
    public static IReadOnlyList<ShortcutBinding> Bindings { get; } =
    [
        // Library (E02-S03): Add folder, also on the toolbar (E13-S03).
        Bind(LibraryCommands.AddFolder, PhysicalKey.O, KeyModifiers.Control | KeyModifiers.Shift),

        // Library (E03-S05): Import files, also on the toolbar.
        Bind(LibraryCommands.ImportFiles, PhysicalKey.I, KeyModifiers.Control | KeyModifiers.Shift),

        // Library (E08-S01-T04): Review pending items. Ctrl+Shift+R is Reveal in the browser, so this takes Ctrl+Alt+R.
        Bind(ReviewCommands.ReviewPending, PhysicalKey.R, KeyModifiers.Control | KeyModifiers.Alt),

        // View (E13-S01)
        Bind(ShellCommands.ToggleNavigation, PhysicalKey.Digit1, KeyModifiers.Control),
        Bind(ShellCommands.ToggleDetails, PhysicalKey.Digit2, KeyModifiers.Control),
        Bind(ShellCommands.CollapseNavigation, PhysicalKey.Digit1, KeyModifiers.Control | KeyModifiers.Shift),
        Bind(ShellCommands.CollapseDetails, PhysicalKey.Digit2, KeyModifiers.Control | KeyModifiers.Shift),
        Bind(NotificationCommands.Toggle, PhysicalKey.N, KeyModifiers.Control | KeyModifiers.Shift),

        // Media browser (E14-S01): thumbnail size while the grid has focus (D046), and opening the focused item.
        Bind(BrowserCommands.LargerThumbnails, PhysicalKey.Equal, scope: ShortcutScopes.Browser),
        Bind(BrowserCommands.SmallerThumbnails, PhysicalKey.Minus, scope: ShortcutScopes.Browser),
        Bind(BrowserCommands.OpenItem, PhysicalKey.Enter, scope: ShortcutScopes.Browser),
        Bind(BrowserCommands.SelectAll, PhysicalKey.A, KeyModifiers.Control, ShortcutScopes.Browser),
        Bind(BrowserCommands.SelectNone, PhysicalKey.Escape, scope: ShortcutScopes.Browser),

        // Item commands (E14-S04): Ctrl+O anywhere (E16-S02); Copy file path as in File Explorer.
        Bind(ItemCommands.OpenInDefaultApp, PhysicalKey.O, KeyModifiers.Control),
        Bind(ItemCommands.OpenInPlayer, PhysicalKey.O, KeyModifiers.Control | KeyModifiers.Alt),
        Bind(ItemCommands.Reveal, PhysicalKey.R, KeyModifiers.Control | KeyModifiers.Shift, ShortcutScopes.Browser),
        Bind(ItemCommands.CopyPath, PhysicalKey.C, KeyModifiers.Control | KeyModifiers.Shift, ShortcutScopes.Browser),
        Bind(FavoriteCommands.Favorite, PhysicalKey.D, KeyModifiers.Control, ShortcutScopes.Browser),
        Bind(FavoriteCommands.Favorite, PhysicalKey.D, KeyModifiers.Control, ShortcutScopes.Viewer),
        Bind(RemoveItemsCommands.Remove, PhysicalKey.Delete, scope: ShortcutScopes.Browser),
        Bind(CollectionItemCommands.MoveEarlier, PhysicalKey.ArrowLeft, KeyModifiers.Alt, ShortcutScopes.Browser),
        Bind(CollectionItemCommands.MoveEarlier, PhysicalKey.ArrowUp, KeyModifiers.Alt, ShortcutScopes.Browser),
        Bind(CollectionItemCommands.MoveLater, PhysicalKey.ArrowRight, KeyModifiers.Alt, ShortcutScopes.Browser),
        Bind(CollectionItemCommands.MoveLater, PhysicalKey.ArrowDown, KeyModifiers.Alt, ShortcutScopes.Browser),
        Bind(CollectionMembership.UndoCommandId, PhysicalKey.Z, KeyModifiers.Control, ShortcutScopes.Browser),
        Bind(FindSimilarCommands.FindSimilar, PhysicalKey.F, KeyModifiers.Control | KeyModifiers.Shift, ShortcutScopes.Browser),

        // Single review (E08-S02-T02, D049): physical keys, live only while Single review has the focus. Plain keys never
        // fire in a text field (TextInputRules), so typing in the editor is safe.
        Bind(SingleReviewCommands.Accept, PhysicalKey.A, scope: ShortcutScopes.Review),
        Bind(SingleReviewCommands.Edit, PhysicalKey.E, scope: ShortcutScopes.Review),
        Bind(SingleReviewCommands.Skip, PhysicalKey.S, scope: ShortcutScopes.Review),
        Bind(SingleReviewCommands.Skip, PhysicalKey.ArrowRight, scope: ShortcutScopes.Review),
        Bind(SingleReviewCommands.Reject, PhysicalKey.X, scope: ShortcutScopes.Review),
        Bind(SingleReviewCommands.Previous, PhysicalKey.ArrowLeft, scope: ShortcutScopes.Review),
        Bind(SingleReviewCommands.Reanalyze, PhysicalKey.R, scope: ShortcutScopes.Review),
        Bind(SingleReviewCommands.Undo, PhysicalKey.Z, KeyModifiers.Control, ShortcutScopes.Review),
        Bind(SingleReviewCommands.Leave, PhysicalKey.Escape, scope: ShortcutScopes.Review),
        Bind(SingleReviewCommands.Grid, PhysicalKey.G, scope: ShortcutScopes.Review),
        Bind(SingleReviewCommands.Save, PhysicalKey.Enter, KeyModifiers.Control, ShortcutScopes.Review),
        Bind(SingleReviewCommands.ToggleZoom, PhysicalKey.Z, scope: ShortcutScopes.Review),
        Bind(SingleReviewCommands.Play, PhysicalKey.Space, scope: ShortcutScopes.Review),

        // Collections in the navigation panel (E11-S02): F2 renames and Delete deletes the selected collection, ahead of the global F2.
        Bind(CollectionCommands.Rename, PhysicalKey.F2, scope: ShortcutScopes.Navigation),
        Bind(CollectionCommands.Delete, PhysicalKey.Delete, scope: ShortcutScopes.Navigation),

        // Metadata editor (E07-S02): F2 anywhere, E where an item has the focus; Ctrl+S and Esc while the editor has it.
        Bind(MetadataEditorCommands.Edit, PhysicalKey.F2),
        Bind(MetadataEditorCommands.Edit, PhysicalKey.E, scope: ShortcutScopes.Browser),
        Bind(MetadataEditorCommands.Edit, PhysicalKey.E, scope: ShortcutScopes.Viewer),
        Bind(MetadataEditorCommands.Save, PhysicalKey.S, KeyModifiers.Control, ShortcutScopes.Editor),
        Bind(MetadataEditorCommands.Cancel, PhysicalKey.Escape, scope: ShortcutScopes.Editor),

        // Undo of the last bulk edit (E07-S03): Ctrl+Z while several items are selected, except in a text field, which
        // keeps it for its own undo. Edit, Undo in the menu works whenever there is something to undo.
        Bind(MetadataEditorCommands.UndoBulkShortcut, PhysicalKey.Z, KeyModifiers.Control),

        // Preview and details panel (E14-S05): previous and next, and Enter opens the item in its default app.
        Bind(BrowserCommands.PreviousItem, PhysicalKey.ArrowLeft, scope: ShortcutScopes.Viewer),
        Bind(BrowserCommands.NextItem, PhysicalKey.ArrowRight, scope: ShortcutScopes.Viewer),
        Bind(ItemCommands.OpenInDefaultApp, PhysicalKey.Enter, scope: ShortcutScopes.Viewer),

        // Search and refresh (E16-S02): Ctrl+F or / focuses the search box (/ only outside text fields); F5 runs the
        // current search or browse again, Ctrl+F5 rescans the library. F also toggles favorite where an item has focus.
        Bind(SearchCommands.FocusSearch, PhysicalKey.F, KeyModifiers.Control),
        Bind(SearchCommands.FocusSearch, PhysicalKey.Slash),
        Bind(SearchCommands.RefreshResults, PhysicalKey.F5),
        Bind(RescanCommands.Rescan, PhysicalKey.F5, KeyModifiers.Control),
        Bind(FavoriteCommands.Favorite, PhysicalKey.F, scope: ShortcutScopes.Browser),
        Bind(FavoriteCommands.Favorite, PhysicalKey.F, scope: ShortcutScopes.Viewer),

        // Duplicates and the import report (D1501): their letter keys. Arrows, Space, Enter and Esc stay with the views.
        Bind(DuplicateCommands.Zoom, PhysicalKey.Z, scope: ShortcutScopes.Duplicates),
        Bind(DuplicateCommands.NotDuplicates, PhysicalKey.I, scope: ShortcutScopes.Duplicates),
        Bind(ReportCommands.Merge, PhysicalKey.M, scope: ShortcutScopes.ImportReport),
        Bind(ReportCommands.Skip, PhysicalKey.S, scope: ShortcutScopes.ImportReport),

        // Tools (E17-S01)
        Bind(SettingsCommands.OpenSettings, PhysicalKey.Comma, KeyModifiers.Control),

        // Help (E16-S01): F1, or ? on a US keyboard.
        Bind(PaletteCommands.Open, PhysicalKey.K, KeyModifiers.Control),
        Bind(ShortcutCommands.ShowReference, PhysicalKey.F1),
        Bind(ShortcutCommands.ShowReference, PhysicalKey.Slash, KeyModifiers.Shift),
        // The full-screen viewer (E14-S08).
        Bind(ViewerCommands.Open, PhysicalKey.F11),
        Bind(ViewerCommands.ToggleFullScreen, PhysicalKey.F11, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.Close, PhysicalKey.Escape, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.Play, PhysicalKey.Space, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.Mute, PhysicalKey.M, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.Slideshow, PhysicalKey.S, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.PreviousFrame, PhysicalKey.Comma, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.NextFrame, PhysicalKey.Period, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.SkipBack, PhysicalKey.ArrowLeft, KeyModifiers.Control, ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.SkipForward, PhysicalKey.ArrowRight, KeyModifiers.Control, ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.Previous, PhysicalKey.ArrowLeft, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.Previous, PhysicalKey.PageUp, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.Next, PhysicalKey.ArrowRight, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.Next, PhysicalKey.PageDown, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.First, PhysicalKey.Home, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.Last, PhysicalKey.End, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.ZoomIn, PhysicalKey.Equal, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.ZoomIn, PhysicalKey.Equal, KeyModifiers.Shift, ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.ZoomIn, PhysicalKey.NumPadAdd, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.ZoomOut, PhysicalKey.Minus, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.ZoomOut, PhysicalKey.NumPadSubtract, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.Fit, PhysicalKey.Digit0, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.Fit, PhysicalKey.NumPad0, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.ActualSize, PhysicalKey.Digit1, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.ActualSize, PhysicalKey.NumPad1, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.MoveLeft, PhysicalKey.ArrowLeft, KeyModifiers.Shift, ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.MoveRight, PhysicalKey.ArrowRight, KeyModifiers.Shift, ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.MoveUp, PhysicalKey.ArrowUp, KeyModifiers.Shift, ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.MoveDown, PhysicalKey.ArrowDown, KeyModifiers.Shift, ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.Metadata, PhysicalKey.I, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.Favorite, PhysicalKey.F, scope: ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.Favorite, PhysicalKey.D, KeyModifiers.Control, ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.OpenDefaultApp, PhysicalKey.O, KeyModifiers.Control, ShortcutScopes.FullScreenViewer),
        Bind(ViewerCommands.OpenPlayer, PhysicalKey.O, KeyModifiers.Control | KeyModifiers.Alt, ShortcutScopes.FullScreenViewer),
    ];

    private static ShortcutBinding Bind(
        string commandId, PhysicalKey key, KeyModifiers modifiers = KeyModifiers.None, string scope = ShortcutScopes.Global)
        => new(commandId, scope, new KeyChord(key, modifiers));
}
