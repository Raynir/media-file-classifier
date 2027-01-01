using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MediaFileClassifier.Ui.Commands.Palette;

/// <summary>
/// A row of the command palette's list.
/// </summary>
public abstract class PaletteRow : ObservableObject;

/// <summary>
/// A heading: "Recently used" or a menu's name.
/// </summary>
/// <param name="title">The heading.</param>
public sealed class PaletteHeading(string title) : PaletteRow
{
    /// <summary>
    /// Gets the heading.
    /// </summary>
    public string Title { get; } = title;
}

/// <summary>
/// A command, or an entry of a submenu in the second step.
/// </summary>
public sealed class PaletteEntry : PaletteRow
{
    /// <summary>
    /// Gets the label shown.
    /// </summary>
    public required string Label { get; init; }

    /// <summary>
    /// Gets the positions of the letters the typed text matched.
    /// </summary>
    public IReadOnlyList<int> Matched { get; init; } = [];

    /// <summary>
    /// Gets the shortcut, or <see langword="null"/>.
    /// </summary>
    public string? Gesture { get; init; }

    /// <summary>
    /// Gets a value indicating whether a check mark shows.
    /// </summary>
    public bool IsChecked { get; init; }

    /// <summary>
    /// Gets a value indicating whether choosing it opens a second step.
    /// </summary>
    public bool HasSubmenu { get; init; }

    /// <summary>
    /// Gets why it can't run, or <see langword="null"/>.
    /// </summary>
    public string? Reason { get; private set; }

    /// <summary>
    /// Gets a value indicating whether it can run.
    /// </summary>
    public bool IsAvailable => Reason is null;

    /// <summary>
    /// Gets what a screen reader says.
    /// </summary>
    public string AccessibleName { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the command, or <see langword="null"/> for a submenu's entry.
    /// </summary>
    internal AppCommand? Command { get; init; }

    /// <summary>
    /// Gets the submenu's entry, or <see langword="null"/> for a command.
    /// </summary>
    internal IMenuEntry? Entry { get; init; }

    internal void Describe(string? reason, Func<PaletteEntry, string> name)
    {
        Reason = reason;
        AccessibleName = name(this);
        OnPropertyChanged(string.Empty);
    }

    internal static bool ShowsCheck(MenuItemToggleType type, bool isChecked) => type != MenuItemToggleType.None && isChecked;
}
