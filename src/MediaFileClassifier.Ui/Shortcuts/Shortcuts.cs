using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace MediaFileClassifier.Ui.Shortcuts;

/// <summary>
/// Attached properties for shortcuts (E16-S01). Mark a view's root with <c>sc:Shortcuts.Scope="browser"</c>
/// (one of <see cref="ShortcutScopes"/>) to make that scope's shortcuts work while focus is inside it.
/// </summary>
public sealed class Shortcuts
{
    /// <summary>
    /// The gestures that the element handles itself while focus is inside it.
    /// </summary>
    public static readonly AttachedProperty<string?> OwnKeysProperty =
        AvaloniaProperty.RegisterAttached<Shortcuts, Control, string?>("OwnKeys");

    /// <summary>
    /// Like <see cref="OwnKeysProperty"/>, for keys the element handles by their physical position (D049).
    /// </summary>
    public static readonly AttachedProperty<string?> OwnPhysicalKeysProperty =
        AvaloniaProperty.RegisterAttached<Shortcuts, Control, string?>("OwnPhysicalKeys");

    /// <summary>
    /// Whether the scope's plain-key shortcuts don't run while a button or drop-down inside it has the focus.
    /// </summary>
    public static readonly AttachedProperty<bool> ScopeYieldsToControlsProperty =
        AvaloniaProperty.RegisterAttached<Shortcuts, Control, bool>("ScopeYieldsToControls");

    /// <summary>
    /// The scope of the shortcuts that work while focus is inside the element.
    /// </summary>
    public static readonly AttachedProperty<string?> ScopeProperty =
        AvaloniaProperty.RegisterAttached<Shortcuts, Control, string?>("Scope");

    private Shortcuts()
    {
    }

    /// <summary>
    /// Gets the element's shortcut scope.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <returns>The scope, or <c>null</c>.</returns>
    public static string? GetScope(Control element) => element.GetValue(ScopeProperty);

    /// <summary>
    /// Sets the element's shortcut scope.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="value">One of <see cref="ShortcutScopes"/>, or <c>null</c>.</param>
    public static void SetScope(Control element, string? value) => element.SetValue(ScopeProperty, value);

    /// <summary>
    /// Gets the gestures that a part of the window handles itself, so no app command takes them while the focus is
    /// there, e.g. "F2 Ctrl+F".
    /// </summary>
    /// <param name="element">The element.</param>
    /// <returns>The gestures, separated by spaces, or <c>null</c>.</returns>
    public static string? GetOwnKeys(Control element) => element.GetValue(OwnKeysProperty);

    /// <summary>
    /// Sets the gestures that a part of the window handles itself.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="value">The gestures, separated by spaces.</param>
    public static void SetOwnKeys(Control element, string? value) => element.SetValue(OwnKeysProperty, value);

    /// <summary>
    /// Gets the keys that a part of the window handles by their physical position.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <returns>Names of <see cref="PhysicalKey"/> values, each optionally after <c>Shift+</c>, separated by spaces, or <c>null</c>.</returns>
    public static string? GetOwnPhysicalKeys(Control element) => element.GetValue(OwnPhysicalKeysProperty);

    /// <summary>
    /// Sets the keys that a part of the window handles by their physical position.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="value">The keys, as in <see cref="GetOwnPhysicalKeys"/>.</param>
    public static void SetOwnPhysicalKeys(Control element, string? value) => element.SetValue(OwnPhysicalKeysProperty, value);

    /// <summary>
    /// Gets whether the element's scope yields its plain keys to a focused button or drop-down.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <returns>Whether it does.</returns>
    public static bool GetScopeYieldsToControls(Control element) => element.GetValue(ScopeYieldsToControlsProperty);

    /// <summary>
    /// Sets whether the element's scope yields its plain keys to a focused button or drop-down.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="value">Whether it does.</param>
    public static void SetScopeYieldsToControls(Control element, bool value) => element.SetValue(ScopeYieldsToControlsProperty, value);
}
