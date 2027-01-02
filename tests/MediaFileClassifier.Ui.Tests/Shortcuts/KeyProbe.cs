using Avalonia.Controls;
using Avalonia.Input;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Shortcuts;

namespace MediaFileClassifier.Ui.Tests.Shortcuts;

/// <summary>
/// Gives a window General shortcuts on the given keys, as a user's own key bindings could, and records which ran. A view
/// that uses such a key itself must keep it.
/// </summary>
internal static class KeyProbe
{
    public static List<KeyChord> Attach(TopLevel window, params KeyChord[] chords)
    {
        var ran = new List<KeyChord>();
        var registry = new CommandRegistry([new Contributor(ran, chords)], TestLocalizer.EnUs(), new Commands.FakeCapabilityGate());
        var bindings = chords.Select((chord, index) => new ShortcutBinding($"probe.{index}", ShortcutScopes.Global, chord)).ToList();
        new ShortcutHandler(new Keymap(registry, bindings), new ShortcutReferenceState()).Attach(window);
        return ran;
    }

    public static KeyChord Chord(PhysicalKey key, KeyModifiers modifiers = KeyModifiers.None) => new(key, modifiers);

    private sealed class Contributor(List<KeyChord> ran, KeyChord[] chords) : ICommandContributor
    {
        public void Register(CommandRegistry registry)
        {
            for (var i = 0; i < chords.Length; i++)
            {
                var chord = chords[i];
                registry.Add(new AppCommand($"probe.{i}", CommandGroups.ShortcutOnly, i, "probe", () => ran.Add(chord)));
            }
        }
    }
}
