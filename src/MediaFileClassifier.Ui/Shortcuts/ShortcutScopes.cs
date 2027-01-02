namespace MediaFileClassifier.Ui.Shortcuts;

/// <summary>
/// The focus contexts a shortcut can belong to (E16-S01). Views mark their root with
/// <c>sc:Shortcuts.Scope="browser"</c>; a key press tries the scopes around the focused element, innermost
/// first, and then <see cref="Global"/>. So the same key can do different things in different scopes.
/// </summary>
public static class ShortcutScopes
{
    /// <summary>Anywhere in the window.</summary>
    public const string Global = "global";

    /// <summary>The media browser: grid and list (E14).</summary>
    public const string Browser = "browser";

    /// <summary>The metadata editor (E07).</summary>
    public const string Editor = "editor";

    /// <summary>Review mode (E08).</summary>
    public const string Review = "review";

    /// <summary>The preview in the details panel (E14-S05) and the full-screen viewer (E14).</summary>
    public const string Viewer = "viewer";

    /// <summary>The full-screen viewer (E14-S08). While it's open, only its keys work.</summary>
    public const string FullScreenViewer = "fullscreen";

    /// <summary>The navigation panel (E11-S02): F2 and Delete act on the selected collection there.</summary>
    public const string Navigation = "navigation";

    /// <summary>The Duplicates view (E12-S03): the letter keys of the comparison.</summary>
    public const string Duplicates = "duplicates";

    /// <summary>The Needs review list of the import report.</summary>
    public const string ImportReport = "importReport";

    /// <summary>
    /// Gets every scope, in the order the shortcut reference lists them.
    /// </summary>
    public static IReadOnlyList<string> All { get; } = [Global, Browser, Editor, Review, Viewer, FullScreenViewer, Duplicates, ImportReport, Navigation];

    /// <summary>
    /// Gets the resource key of a scope's name in the shortcut reference, e.g. <c>Shortcuts_Scope_Global</c>.
    /// </summary>
    /// <param name="scope">One of the scopes.</param>
    /// <returns>The resource key.</returns>
    public static string NameKey(string scope) => "Shortcuts_Scope_" + char.ToUpperInvariant(scope[0]) + scope[1..];
}
