using CommunityToolkit.Mvvm.ComponentModel;

namespace MediaFileClassifier.Ui.Commands.Palette;

/// <summary>
/// Whether the command palette is open, apart from its view model so that the command and the shortcut handler
/// don't need the commands.
/// </summary>
public sealed partial class CommandPaletteState : ObservableObject
{
    /// <summary>
    /// Gets or sets a value indicating whether the palette is open.
    /// </summary>
    [ObservableProperty]
    public partial bool IsOpen { get; set; }
}
