using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.Shell.Tray;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Desktop.Platform;

/// <summary>
/// The icon in the notification area of the Windows taskbar (E05-S07), drawn with Avalonia's <see cref="TrayIcon"/>,
/// which also puts it back when Explorer restarts.
/// </summary>
internal sealed partial class WindowsTrayIcon : ITrayIcon, IDisposable
{
    private readonly ILogger<WindowsTrayIcon> logger;
    private readonly Dictionary<TrayBadge, WindowIcon> images = [];
    private readonly NativeMenuItem library = new() { IsEnabled = false };
    private readonly NativeMenuItem status = new() { IsEnabled = false };
    private readonly NativeMenuItem open;
    private readonly NativeMenuItem pause;
    private readonly NativeMenuItem quitWhenDone;
    private readonly NativeMenuItem quit;
    private TrayIcon? icon;
    private bool broken;

    public WindowsTrayIcon(ILogger<WindowsTrayIcon> logger)
    {
        this.logger = logger;
        open = Item(() => OpenRequested?.Invoke(this, EventArgs.Empty));
        pause = Item(() => PauseRequested?.Invoke(this, EventArgs.Empty));
        quitWhenDone = Item(() => QuitWhenDoneRequested?.Invoke(this, EventArgs.Empty));
        quitWhenDone.ToggleType = MenuItemToggleType.CheckBox;
        quit = Item(() => QuitRequested?.Invoke(this, EventArgs.Empty));
    }

    /// <inheritdoc />
    public event EventHandler? OpenRequested;

    /// <inheritdoc />
    public event EventHandler? PauseRequested;

    /// <inheritdoc />
    public event EventHandler? QuitRequested;

    /// <inheritdoc />
    public event EventHandler? QuitWhenDoneRequested;

    /// <inheritdoc />
    /// <remarks>Avalonia doesn't tell when Windows refuses the icon, which happens without a taskbar, so this looks for one.</remarks>
    public bool IsAvailable => !broken && NativeMethods.FindWindow("Shell_TrayWnd", null) != nint.Zero;

    /// <inheritdoc />
    public bool Show(TrayContent content)
    {
        try
        {
            library.Header = MenuText(content.Library ?? string.Empty);
            library.IsVisible = content.Library is not null;
            status.Header = MenuText(content.Status);
            open.Header = content.OpenLabel;
            pause.Header = content.PauseLabel;
            pause.IsEnabled = content.CanPause;
            quitWhenDone.Header = content.QuitWhenDoneLabel;
            quitWhenDone.IsVisible = content.QuitWhenDoneLabel is not null;
            quitWhenDone.IsChecked = content.QuitsWhenDone;
            quit.Header = content.QuitLabel;

            icon ??= Create();
            icon.ToolTipText = content.ToolTip;
            icon.Icon = Image(content.Badge);
            icon.IsVisible = true;
            return true;
        }
#pragma warning disable CA1031 // Whatever goes wrong, the window must not be hidden without an icon.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            broken = true;
            LogFailed(exception);
            return false;
        }
    }

    /// <inheritdoc />
    public void Hide()
    {
        if (icon is not null)
        {
            icon.IsVisible = false;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        icon?.Dispose();
        icon = null;
    }

    // An underscore in a menu text marks an access key.
    private static string MenuText(string text) => text.Replace("_", "__", StringComparison.Ordinal);

    private static NativeMenuItem Item(Action run)
    {
        ICommand command = new RelayCommand(run);
        return new NativeMenuItem { Command = command };
    }

    private TrayIcon Create()
    {
        var created = new TrayIcon
        {
            IsVisible = false,
            Menu = [library, status, new NativeMenuItemSeparator(), open, pause, quitWhenDone, new NativeMenuItemSeparator(), quit],
        };
        created.Clicked += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);

        // An icon that isn't attached to the application never reaches Windows, and Avalonia doesn't say so.
        TrayIcon.SetIcons(Application.Current ?? throw new InvalidOperationException("The app hasn't started."), [created]);
        return created;
    }

    private WindowIcon Image(TrayBadge badge)
    {
        if (!images.TryGetValue(badge, out var image))
        {
            var name = badge switch
            {
                TrayBadge.Working => "tray-working",
                TrayBadge.Paused => "tray-paused",
                TrayBadge.Attention => "tray-attention",
                _ => "tray",
            };
            using var stream = AssetLoader.Open(new Uri($"avares://MediaFileClassifier.Desktop/Assets/{name}.ico"));
            image = new WindowIcon(stream);
            images.Add(badge, image);
        }

        return image;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The tray icon couldn't be shown")]
    private partial void LogFailed(Exception exception);
}
