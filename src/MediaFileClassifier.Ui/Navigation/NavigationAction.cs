using System.Windows.Input;
using Avalonia.Input;

namespace MediaFileClassifier.Ui.Navigation;

/// <summary>
/// An action in the context menu of a navigation entry or section header, such as Rename for a collection.
/// </summary>
/// <param name="Label">The text shown.</param>
/// <param name="Command">What it does.</param>
/// <param name="Key">The key that runs it while the entry is selected, such as F2, or <see langword="null"/> for none.</param>
/// <param name="StartsGroup">Whether the menu puts a separator before it.</param>
public sealed record NavigationAction(string Label, ICommand Command, Key? Key = null, bool StartsGroup = false);
