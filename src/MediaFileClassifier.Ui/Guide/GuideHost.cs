using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Settings;
using MediaFileClassifier.Ui.Shell;

namespace MediaFileClassifier.Ui.Guide;

/// <summary>What the guide needs from the app around it.</summary>
public interface IGuideHost
{
    /// <summary>Gets a value indicating whether the app has a modal dialog open.</summary>
    bool IsDialogOpen { get; }

    /// <summary>Watches for windows that open or close.</summary>
    /// <param name="changed">Called on the UI thread after each.</param>
    /// <returns>Stops watching when disposed.</returns>
    IDisposable WatchDialogs(Action changed);

    /// <summary>Brings the main window to the front and runs a command there.</summary>
    /// <param name="command">The command.</param>
    void Run(AppCommand command);

    /// <summary>Opens the Settings window at a page.</summary>
    /// <param name="category">One of <see cref="SettingCategories.All"/>.</param>
    void OpenSettings(string category);
}

/// <summary>The guide's host in the desktop app.</summary>
public sealed class GuideHost(Lazy<SettingsWindowPresenter> settings, IAppPresence? presence = null) : IGuideHost
{
    private bool isRunning;

    /// <inheritdoc />
    public bool IsDialogOpen => Desktop?.Windows.Any(window => window.IsDialog && window.IsVisible) ?? false;

    private static IClassicDesktopStyleApplicationLifetime? Desktop =>
        Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;

    /// <inheritdoc />
    public IDisposable WatchDialogs(Action changed)
    {
        // Posted: a closing dialog is still in the window list while its event runs.
        void Notify(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(changed);

        var opened = Window.WindowOpenedEvent.AddClassHandler(typeof(Window), Notify);
        var closed = Window.WindowClosedEvent.AddClassHandler(typeof(Window), Notify);
        return new Watch(opened, closed);
    }

    /// <inheritdoc />
    public void Run(AppCommand command)
    {
        // A second click must not stack another folder picker, which isn't a window the guide can see.
        if (isRunning)
        {
            return;
        }

        isRunning = true;
        presence?.BringToFront();
        Dispatcher.UIThread.Post(() => _ = RunAsync(command));
    }

    /// <inheritdoc />
    public void OpenSettings(string category)
    {
        // The settings window is owned by the main window, so it doesn't show while that is minimized.
        presence?.BringToFront();
        settings.Value.Show(category);
    }

    private async Task RunAsync(AppCommand command)
    {
        try
        {
            await command.ExecuteAsync();
        }
        finally
        {
            isRunning = false;
        }
    }

    private sealed class Watch(IDisposable opened, IDisposable closed) : IDisposable
    {
        public void Dispose()
        {
            opened.Dispose();
            closed.Dispose();
        }
    }
}
