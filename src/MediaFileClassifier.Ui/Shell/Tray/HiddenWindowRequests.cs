using System.Globalization;

namespace MediaFileClassifier.Ui.Shell.Tray;

/// <summary>
/// Tells a second start since when this copy's window has been hidden, so it can choose the one hidden last (D1341).
/// </summary>
/// <param name="tray">Hides and shows the window.</param>
public sealed class HiddenSinceRequest(WindowTray tray) : ICopyRequestHandler
{
    /// <summary>The request's name.</summary>
    public const string RequestName = "hidden-since";

    /// <inheritdoc />
    public string Name => RequestName;

    /// <inheritdoc />
    public string? Handle(string? argument) =>
        tray is { IsQuitting: false, HiddenSince: { } since } ? since.UtcTicks.ToString(CultureInfo.InvariantCulture) : null;
}

/// <summary>
/// Brings this copy's hidden window back for a second start, which then ends itself (D1341).
/// </summary>
/// <param name="tray">Hides and shows the window.</param>
public sealed class ShowHiddenWindowRequest(WindowTray tray) : ICopyRequestHandler
{
    /// <summary>The request's name.</summary>
    public const string RequestName = "show-hidden-window";

    /// <inheritdoc />
    public string Name => RequestName;

    /// <inheritdoc />
    public string? Handle(string? argument)
    {
        if (tray.IsQuitting || tray.HiddenSince is null)
        {
            return null;
        }

        tray.Show();
        return "shown";
    }
}
