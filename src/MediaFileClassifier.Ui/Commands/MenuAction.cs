using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MediaFileClassifier.Ui.Commands;

/// <summary>
/// A menu entry that runs a function and is not a registered command, e.g. one collection in "Add to collection": the
/// entries of a <see cref="DynamicSubmenu"/> come and go with the context.
/// </summary>
public sealed class MenuAction : ObservableObject, IMenuEntry
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MenuAction"/> class.
    /// </summary>
    /// <param name="label">The text, shown as it is: an underscore is not an access key.</param>
    /// <param name="run">What the entry does.</param>
    /// <param name="icon">The icon, or <see langword="null"/>.</param>
    public MenuAction(string label, Func<Task> run, Geometry? icon = null)
    {
        PlainLabel = label;
        Label = label.Replace("_", "__", StringComparison.Ordinal);
        Command = new AsyncRelayCommand(run);
        Icon = icon;
    }

    /// <inheritdoc />
    public string Label { get; }

    /// <inheritdoc />
    public string PlainLabel { get; }

    /// <inheritdoc />
    public ICommand? Command { get; }

    /// <inheritdoc />
    public Geometry? Icon { get; }

    /// <inheritdoc />
    public bool IsVisible => true;

    /// <inheritdoc />
    public IReadOnlyList<IMenuEntry>? Items => null;

    /// <inheritdoc />
    KeyGesture? IMenuEntry.Gesture => null;

    /// <inheritdoc />
    MenuItemToggleType IMenuEntry.ToggleType => MenuItemToggleType.None;

    /// <inheritdoc />
    bool IMenuEntry.IsChecked => false;

    /// <inheritdoc />
    string? IMenuEntry.DisabledReason => null;
}
