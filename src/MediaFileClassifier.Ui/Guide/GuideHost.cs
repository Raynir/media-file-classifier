using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Settings;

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
public sealed class GuideHost(Lazy<SettingsWindowPresenter> settings) : IGuideHost
{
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
        if (Desktop?.MainWindow is { } main)
        {
            if (main.WindowState == WindowState.Minimized)
            {
                main.WindowState = WindowState.Normal;
            }

            main.Activate();
        }

        Dispatcher.UIThread.Post(() => _ = command.ExecuteAsync());
    }

    /// <inheritdoc />
    public void OpenSettings(string category) => settings.Value.Show(category);

    private sealed class Watch(IDisposable opened, IDisposable closed) : IDisposable
    {
        public void Dispose()
        {
            opened.Dispose();
            closed.Dispose();
        }
    }
}
