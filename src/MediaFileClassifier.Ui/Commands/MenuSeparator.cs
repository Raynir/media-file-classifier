using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MediaFileClassifier.Ui.Commands;

/// <summary>
/// A line between groups of menu entries.
/// </summary>
public sealed class MenuSeparator : ObservableObject, IMenuEntry
{
    private readonly Func<bool>? isVisible;

    /// <summary>
    /// Initializes a new instance of the <see cref="MenuSeparator"/> class.
    /// </summary>
    /// <param name="isVisible">Whether the line is shown, or <see langword="null"/> for always.</param>
    public MenuSeparator(Func<bool>? isVisible = null) => this.isVisible = isVisible;

    /// <summary>
    /// Reads the visibility again.
    /// </summary>
    public void Refresh() => OnPropertyChanged(nameof(IsVisible));

    /// <inheritdoc />
    public string Label => "-";

    /// <inheritdoc />
    public string PlainLabel => string.Empty;

    /// <inheritdoc />
    public bool IsVisible => isVisible?.Invoke() ?? true;

    /// <inheritdoc />
    ICommand? IMenuEntry.Command => null;

    /// <inheritdoc />
    KeyGesture? IMenuEntry.Gesture => null;

    /// <inheritdoc />
    MenuItemToggleType IMenuEntry.ToggleType => MenuItemToggleType.None;

    /// <inheritdoc />
    bool IMenuEntry.IsChecked => false;

    /// <inheritdoc />
    string? IMenuEntry.DisabledReason => null;

    /// <inheritdoc />
    Geometry? IMenuEntry.Icon => null;

    /// <inheritdoc />
    IReadOnlyList<IMenuEntry>? IMenuEntry.Items => null;
}
