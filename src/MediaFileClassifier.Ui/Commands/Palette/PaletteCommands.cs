namespace MediaFileClassifier.Ui.Commands.Palette;

/// <summary>
/// The command that opens and closes the command palette (E13-S09).
/// </summary>
public sealed class PaletteCommands : ICommandContributor
{
    /// <summary>
    /// ID of the command.
    /// </summary>
    public const string Open = "view.command-palette";

    private readonly CommandPaletteState state;

    /// <summary>
    /// Initializes a new instance of the <see cref="PaletteCommands"/> class.
    /// </summary>
    /// <param name="state">Whether the palette is open.</param>
    public PaletteCommands(CommandPaletteState state)
    {
        this.state = state;
    }

    /// <inheritdoc />
    public void Register(CommandRegistry registry)
        => registry.Add(new AppCommand(Open, CommandGroups.Tools, 300, "Command_CommandPalette", () => state.IsOpen = !state.IsOpen)
        {
            IconKey = "Icon.Search",
        });
}
