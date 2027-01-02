using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Shell;
using MediaFileClassifier.Ui.ViewModels.Guide;
using MediaFileClassifier.Ui.Views.Guide;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.Ui.Guide;

/// <summary>
/// The guide's one window (D1505). It isn't owned by the main window, so it can sit behind it, and it closes when the
/// main window closes or goes to the tray. Its place, size and last topic are remembered.
/// </summary>
public sealed partial class GuidePresenter(GuideViewModel viewModel, ISettingsService settings, ILogger<GuidePresenter> logger)
{
    private GuideWindow? window;
    private WindowPlacement? normal;
    private WindowState restored;

    /// <summary>Gets a value indicating whether the platform has windows.</summary>
    public static bool IsSupported => Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime;

    /// <summary>
    /// Opens the guide, or brings it to the front. Without a topic it shows the last one.
    /// </summary>
    /// <param name="topicId">Topic to show.</param>
    /// <param name="anchor">Heading to scroll to.</param>
    public void Show(string? topicId = null, string? anchor = null)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } main })
        {
            return;
        }

        if (window is not null)
        {
            if (window.WindowState == WindowState.Minimized)
            {
                window.WindowState = restored;
            }

            window.Activate();
            if (topicId is not null)
            {
                viewModel.Open(topicId, anchor, focusTitle: true);
            }

            return;
        }

        Open(main, topicId, anchor);
    }

    /// <summary>Where to open the window: the remembered place if it is still on a screen, else the app's center.</summary>
    /// <param name="saved">The remembered placement.</param>
    /// <param name="size">The window's size when nothing is remembered.</param>
    /// <param name="main">The main window's position in pixels and size.</param>
    /// <param name="scaling">Scaling of the screen.</param>
    /// <param name="workingAreas">Each screen's working area.</param>
    /// <returns>The placement to use.</returns>
    public static WindowPlacement Place(
        WindowPlacement? saved,
        Size size,
        (PixelPoint Position, Size Size) main,
        double scaling,
        IReadOnlyList<PixelRect> workingAreas)
    {
        if (saved is not null && (workingAreas.Count == 0 || MonitorSetup.IsReachable(saved, scaling, workingAreas)))
        {
            return saved;
        }

        var (width, height) = saved is null ? (size.Width, size.Height) : (saved.Width, saved.Height);
        var x = main.Position.X + (int)((main.Size.Width - width) * scaling / 2);
        var y = main.Position.Y + (int)((main.Size.Height - height) * scaling / 2);
        return new WindowPlacement(x, Math.Max(y, workingAreas.Count == 0 ? y : workingAreas.Min(area => area.Y)), width, height, saved?.IsMaximized ?? false);
    }

    private void Open(Window main, string? topicId, string? anchor)
    {
        viewModel.Start(topicId ?? settings.Current.Guide?.Topic, anchor, focusTitle: topicId is not null);
        var opened = new GuideWindow { DataContext = viewModel };
        var placement = Place(
            settings.Current.Guide?.Placement,
            new Size(opened.Width, opened.Height),
            (main.Position, main.ClientSize),
            main.Screens.Primary?.Scaling ?? 1,
            [.. main.Screens.All.Select(screen => screen.WorkingArea)]);
        opened.WindowStartupLocation = WindowStartupLocation.Manual;
        opened.Position = new PixelPoint(placement.X, placement.Y);
        opened.Width = placement.Width;
        opened.Height = placement.Height;
        normal = placement with { IsMaximized = false };
        if (placement.IsMaximized)
        {
            opened.WindowState = WindowState.Maximized;
        }

        EventHandler mainClosed = (_, _) => opened.Close();
        EventHandler<AvaloniaPropertyChangedEventArgs> mainChanged = (_, e) =>
        {
            // Hidden means the tray; a minimized window stays visible.
            if (e.Property == Visual.IsVisibleProperty && !main.IsVisible)
            {
                opened.Close();
            }
        };
        main.Closed += mainClosed;
        main.PropertyChanged += mainChanged;
        opened.PositionChanged += (_, _) => Track(opened);
        opened.SizeChanged += (_, _) => Track(opened);
        opened.Closing += (_, _) => Remember(opened);
        opened.Closed += (_, _) =>
        {
            main.Closed -= mainClosed;
            main.PropertyChanged -= mainChanged;
            window = null;
        };
        window = opened;
        opened.Show();
    }

    private void Track(GuideWindow opened)
    {
        if (opened.WindowState != WindowState.Minimized)
        {
            restored = opened.WindowState;
        }

        if (opened.WindowState == WindowState.Normal)
        {
            normal = new WindowPlacement(opened.Position.X, opened.Position.Y, opened.ClientSize.Width, opened.ClientSize.Height, false);
        }
    }

    private void Remember(GuideWindow opened)
    {
        if (normal is null)
        {
            return;
        }

        var placement = normal with { IsMaximized = opened.WindowState == WindowState.Maximized };
        try
        {
            settings.Update(current => current with { Guide = new GuideState(viewModel.Page?.Id, placement) });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogSaveFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The guide's place couldn't be saved.")]
    private static partial void LogSaveFailed(ILogger logger, Exception exception);
}
