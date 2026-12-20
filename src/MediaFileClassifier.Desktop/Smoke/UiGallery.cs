#if DEBUG
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using MediaFileClassifier.Ui.Controls;

namespace MediaFileClassifier.Desktop.Smoke;

/// <summary>
/// A window with the shared 1.7.0 UI pieces (MFC-1171), for the <c>gallery</c> smoke step: the new icons, matched
/// words highlighted, the FFmpeg link and two state pages, in one theme. Debug builds only.
/// </summary>
internal static class UiGallery
{
    private static readonly string[] IconKeys = ["Visual", "Speech", "SpeechOff", "Title", "Description", "TextScan", "File", "Tag", "Download", "Warning"];

    internal static Window Create(ThemeVariant theme)
    {
        var panel = new StackPanel { Margin = new Thickness(24), Spacing = 16 };
        var icons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20 };
        foreach (var key in IconKeys)
        {
            var cell = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
            cell.Children.Add(new PathIcon { Data = (Geometry)Application.Current!.FindResource("Icon." + key)!, Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Center });
            cell.Children.Add(new TextBlock { Text = key, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center });
            icons.Children.Add(cell);
        }

        panel.Children.Add(icons);
        panel.Children.Add(new HighlightedText
        {
            Source = "Transcript: … we watched the sunset over the beach and the Sunset Café …",
            Terms = ["sunset", "beach"],
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new HighlightedText
        {
            Source = "Закат на пляже: мы смотрели закат над морем",
            Terms = ["ЗАКАТ", "морем", "над морем"],
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new SelectableHighlightedText
        {
            Source = "Selectable: select me, the matched words stay highlighted (sunset).",
            Terms = ["sunset", "words"],
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new FfmpegDownloadLink());

        var states = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 16 };
        var noSpeech = new EmptyStateView
        {
            Icon = (Geometry)Application.Current!.FindResource("Icon.SpeechOff")!,
            Title = "No speech detected",
            Body = "Only music or background sound was found.",
        };
        var ffmpeg = new EmptyStateView
        {
            Icon = (Geometry)Application.Current!.FindResource("Icon.Warning")!,
            Title = "Transcripts need FFmpeg",
            Body = "FFmpeg takes the sound out of videos so it can be transcribed. It isn't installed on this computer.",
            Content = new StackPanel
            {
                Spacing = 8,
                Children = { new FfmpegDownloadLink { HorizontalAlignment = HorizontalAlignment.Center }, new Button { Content = "Open FFmpeg folder", HorizontalAlignment = HorizontalAlignment.Center } },
            },
        };
        Grid.SetColumn(ffmpeg, 1);
        states.Children.Add(noSpeech);
        states.Children.Add(ffmpeg);
        panel.Children.Add(states);

        var window = new Window
        {
            Title = "UI groundwork (smoke gallery)",
            Width = 960,
            Height = 560,
            RequestedThemeVariant = theme,
            Content = new Border { Padding = default, Child = panel, Background = (IBrush)Application.Current!.FindResource(theme, "Brush.Surface.Content")! },
        };
        return window;
    }
}
#endif
