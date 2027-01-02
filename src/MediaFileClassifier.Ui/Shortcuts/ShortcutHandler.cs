using MediaFileClassifier.Ui.Commands.Palette;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.Controls;
using MediaFileClassifier.Ui.Libraries;
using MediaFileClassifier.Ui.Shell;

namespace MediaFileClassifier.Ui.Shortcuts;

/// <summary>
/// Runs commands from key presses in a window (E16-S01-T01, T02). It looks at the physical key (D049) before
/// the focused control sees it, tries the scopes around the focused element and then the global scope, and
/// leaves text editing keys to a focused text field. Esc in a text field reaches shortcuts only if the field
/// doesn't handle it.
/// </summary>
public sealed class ShortcutHandler
{
    private readonly Keymap keymap;
    private readonly ShortcutReferenceState reference;
    private readonly LibraryOpener? opener;
    private readonly ShellRegions? regions;
    private readonly CommandPaletteState? palette;

    /// <summary>
    /// Initializes a new instance of the <see cref="ShortcutHandler"/> class.
    /// </summary>
    /// <param name="keymap">The keymap.</param>
    /// <param name="reference">Whether the shortcut reference is open; while it is, only its own shortcut works.</param>
    /// <param name="opener">No shortcut runs while it opens a library, or <see langword="null"/> for none.</param>
    /// <param name="regions">While the full-screen viewer is open, only its shortcuts run, or <see langword="null"/>
    /// without a viewer.</param>
    /// <param name="palette">The command palette (E13-S09).</param>
    public ShortcutHandler(Keymap keymap, ShortcutReferenceState reference, LibraryOpener? opener = null, ShellRegions? regions = null, CommandPaletteState? palette = null)
    {
        this.palette = palette;
        this.regions = regions;
        this.opener = opener;
        this.keymap = keymap;
        this.reference = reference;
    }

    /// <summary>
    /// Starts handling shortcuts in a window or other top-level.
    /// </summary>
    /// <param name="topLevel">The window.</param>
    public void Attach(TopLevel topLevel)
    {
        topLevel.AddHandler(InputElement.KeyDownEvent, OnKeyDownBeforeFocusedControl, RoutingStrategies.Tunnel);
        topLevel.AddHandler(InputElement.KeyDownEvent, OnKeyDownAfterFocusedControl, RoutingStrategies.Bubble);
    }

    private static Control? FocusedElement(object? sender)
        => (sender as TopLevel)?.FocusManager?.GetFocusedElement() as Control;

    private static IEnumerable<string> ScopesAround(Control? focused, KeyChord chord)
    {
        var onControl = chord.Modifiers == KeyModifiers.None && focused is Button or ComboBox;
        return focused?.GetSelfAndVisualAncestors()
            .OfType<Control>()
            .Where(element => !onControl || !Shortcuts.GetScopeYieldsToControls(element))
            .Select(Shortcuts.GetScope)
            .OfType<string>() ?? [];
    }

    private static bool IsOwnKey(Control? focused, KeyEventArgs e)
        => focused?.GetSelfAndVisualAncestors()
            .OfType<Control>()
            .Select(Shortcuts.GetOwnKeys)
            .OfType<string>()
            .Any(keys => keys.Split(' ').Any(gesture => KeyGesture.Parse(gesture).Matches(e))) == true;

    private static bool IsOwnPhysicalKey(Control? focused, KeyChord chord)
        => focused?.GetSelfAndVisualAncestors()
            .OfType<Control>()
            .Select(Shortcuts.GetOwnPhysicalKeys)
            .OfType<string>()
            .Any(keys => keys.Split(' ').Any(key => ParsePhysical(key) == chord)) == true;

    private static KeyChord ParsePhysical(string key)
    {
        const string shift = "Shift+";
        return key.StartsWith(shift, StringComparison.Ordinal)
            ? new KeyChord(Enum.Parse<PhysicalKey>(key[shift.Length..]), KeyModifiers.Shift)
            : new KeyChord(Enum.Parse<PhysicalKey>(key), KeyModifiers.None);
    }

    private void OnKeyDownBeforeFocusedControl(object? sender, KeyEventArgs e)
    {
        var chord = new KeyChord(e.PhysicalKey, e.KeyModifiers);
        var focused = FocusedElement(sender);
        if (e.Handled || (focused is TextBox && TextInputRules.IsReservedForText(chord)) || TextInputRules.IsActivationKeyForButton(focused, chord)
            || IsOwnKey(focused, e) || IsOwnPhysicalKey(focused, chord))
        {
            return;
        }

        Run(chord, focused, e);
    }

    private void OnKeyDownAfterFocusedControl(object? sender, KeyEventArgs e)
    {
        var focused = FocusedElement(sender);
        if (!e.Handled && e.PhysicalKey == PhysicalKey.Escape && focused is TextBox)
        {
            Run(new KeyChord(e.PhysicalKey, e.KeyModifiers), focused, e);
        }
    }

    private void Run(KeyChord chord, Control? focused, KeyEventArgs e)
    {
        // A card above the full-screen viewer has the keys: Esc closes the card, not the viewer (MFC-487).
        if (regions?.Viewer is not null && focused?.FindAncestorOfType<OverlayCardHost>(includeSelf: true) is not null)
        {
            return;
        }

        var found = regions?.Viewer is not null
            ? keymap.FindOnly(chord, ShortcutScopes.FullScreenViewer)
            : keymap.Find(chord, ScopesAround(focused, chord));
        if (chord.Key == PhysicalKey.None || found is not { } command)
        {
            return;
        }

        // While the command palette is open, the keys are its own; only its shortcut still acts.
        if (palette is { IsOpen: true } && command.Id != PaletteCommands.Open)
        {
            return;
        }

        e.Handled = true;
        // Nothing runs on a library that is closing (E02-S08).
        if (opener is not { IsOpening: true } && (!reference.IsOpen || command.Id == ShortcutCommands.ShowReference))
        {
            _ = command.ExecuteAsync();
        }
    }
}
