namespace MediaFileClassifier.Ui.Commands;

/// <summary>
/// The main menu groups, in menu order (E13-S05).
/// </summary>
public static class CommandGroups
{
    /// <summary>Library: create, open, rescan and close libraries, exit.</summary>
    public const string Library = "library";

    /// <summary>Edit: undo, select all, edit metadata.</summary>
    public const string Edit = "edit";

    /// <summary>View: panels, layout, theme.</summary>
    public const string View = "view";

    /// <summary>Item: actions on the selected items.</summary>
    public const string Item = "item";

    /// <summary>Tools: settings and developer tools.</summary>
    public const string Tools = "tools";

    /// <summary>Help: logs, shortcuts, about.</summary>
    public const string Help = "help";

    /// <summary>Shortcut only: commands that have a key but no menu entry. Not in <see cref="All"/>.</summary>
    public const string ShortcutOnly = "shortcut-only";

    /// <summary>
    /// Gets every group in menu order.
    /// </summary>
    public static IReadOnlyList<string> All { get; } = [Library, Edit, View, Item, Tools, Help];

    /// <summary>
    /// Gets the resource key of a group's menu header, e.g. <c>Menu_Library</c>.
    /// </summary>
    /// <param name="group">The group.</param>
    /// <returns>The resource key.</returns>
    public static string HeaderKey(string group) => "Menu_" + char.ToUpperInvariant(group[0]) + group[1..];
}

/// <summary>
/// The order of the commands in the Help menu (E19, MFC-1160), fixed in one place so the stories that add commands
/// don't renumber each other. Gaps are left on purpose.
/// </summary>
public static class HelpOrder
{
    /// <summary>The guide, first in the menu (D1506).</summary>
    public const int Guide = 100;

    /// <summary>Keyboard shortcuts.</summary>
    public const int KeyboardShortcuts = 105;

    /// <summary>Update available (auto-update).</summary>
    public const int UpdateAvailable = 200;

    /// <summary>Check for updates (auto-update).</summary>
    public const int CheckForUpdates = 210;

    /// <summary>Setup wizard (first-run wizard).</summary>
    public const int SetupWizard = 110;

    /// <summary>Open log folder.</summary>
    public const int OpenLogFolder = 300;

    /// <summary>Copy diagnostics (diagnostics).</summary>
    public const int CopyDiagnostics = 310;

    /// <summary>About.</summary>
    public const int About = 400;
}
