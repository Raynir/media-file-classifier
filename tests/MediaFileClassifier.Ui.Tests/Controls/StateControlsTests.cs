using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MediaFileClassifier.Ui.Controls;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Tests.Controls;

/// <summary>
/// Tests for <see cref="FfmpegDownloadLink"/> and <see cref="EmptyStateView"/> (MFC-1171).
/// </summary>
public sealed class StateControlsTests
{
    [Fact]
    public Task FfmpegDownloadLink_OpensTheOfficialWindowsBuildsPage() => Show(() => new FfmpegDownloadLink(), (window, link) =>
    {
        Assert.Equal(new Uri("https://ffmpeg.org/download.html#build-windows"), link.NavigateUri);
    });

    [Fact]
    public Task FfmpegDownloadLink_HasTheCaptionTheIconAndTheAccessibleName() => Show(() => new FfmpegDownloadLink(), (window, link) =>
    {
        var texts = link.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).ToList();
        Assert.Contains(Localizer.Current["Ffmpeg_DownloadLink"], texts);
        Assert.Equal("Download FFmpeg, opens in your browser", AutomationProperties.GetName(link));
        Assert.Single(link.GetVisualDescendants().OfType<PathIcon>());
    });

    [Fact]
    public Task FfmpegDownloadLink_CanBeFocusedAndIsSizedByItsContent() => Show(() => new FfmpegDownloadLink(), (window, link) =>
    {
        Assert.True(link.Focusable);
        Assert.True(link.Bounds.Width > 0 && link.Bounds.Height > 0);
    });

    [Fact]
    public Task EmptyStateView_ShowsIconTitleBodyAndTheButtons() => Show(() => new EmptyStateView(), (window, view) =>
    {
        view.Icon = (Avalonia.Media.Geometry)Avalonia.Application.Current!.FindResource("Icon.SpeechOff")!;
        view.Title = "No speech detected";
        view.Body = "Only music or background sound was found.";
        view.Content = new Button { Content = "Try again" };
        Dispatcher.UIThread.RunJobs();

        var texts = view.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsVisible).Select(text => text.Text).ToList();
        Assert.Contains("No speech detected", texts);
        Assert.Contains("Only music or background sound was found.", texts);
        Assert.True(view.GetVisualDescendants().OfType<PathIcon>().Single().IsVisible);
        Assert.Single(view.GetVisualDescendants().OfType<Button>());
    });

    [Fact]
    public Task EmptyStateView_HidesThePartsThatAreEmpty() => Show(() => new EmptyStateView(), (window, view) =>
    {
        view.Title = "Only a title";
        Dispatcher.UIThread.RunJobs();

        Assert.False(view.GetVisualDescendants().OfType<PathIcon>().Single().IsVisible);
        Assert.Single(view.GetVisualDescendants().OfType<TextBlock>(), text => text.IsVisible);
        Assert.False(view.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().Last().IsVisible);
    });

    [Fact]
    public Task EmptyStateView_TheContentCanHoldTheFfmpegLink() => Show(() => new EmptyStateView(), (window, view) =>
    {
        view.Title = "Transcripts need FFmpeg";
        view.Content = new FfmpegDownloadLink();
        Dispatcher.UIThread.RunJobs();

        Assert.Single(view.GetVisualDescendants().OfType<FfmpegDownloadLink>());
    });

    private static Task Show<T>(Func<T> create, Action<Window, T> test)
        where T : Control => TestApp.RunAsync(() =>
    {
        var control = create();
        var window = new Window { Width = 600, Height = 400, Content = control };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            test(window, control);
        }
        finally
        {
            window.Close();
        }
    });
}
