using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;

namespace MediaFileClassifier.Ui.Platform;

/// <summary>
/// Opens a web address in the user's browser (E19-S08), so commands can be tested without a window.
/// </summary>
public interface ILinkLauncher
{
    /// <summary>
    /// Opens an address.
    /// </summary>
    /// <param name="address">The address.</param>
    /// <returns><see langword="true"/> if the browser was started.</returns>
    Task<bool> OpenAsync(Uri address);
}

/// <summary>
/// Opens addresses through Avalonia's launcher, which works on every platform head.
/// </summary>
public sealed class AvaloniaLinkLauncher : ILinkLauncher
{
    /// <inheritdoc />
    public async Task<bool> OpenAsync(Uri address)
    {
        var topLevel = Application.Current?.ApplicationLifetime switch
        {
            IClassicDesktopStyleApplicationLifetime desktop => desktop.MainWindow,
            ISingleViewApplicationLifetime singleView => TopLevel.GetTopLevel(singleView.MainView),
            _ => null,
        };
        return topLevel is not null && await topLevel.Launcher.LaunchUriAsync(address);
    }
}
