using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MediaFileClassifier.Ui.Tests.Theming;

/// <summary>
/// A placeholder such as "Search" is readable: at least 4.5:1 on its box in both themes, with whatever opacity the
/// control theme puts on top (H2, MFC-1260).
/// </summary>
public sealed class PlaceholderContrastTests
{
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public Task Placeholder_HasOrdinaryContrastOnItsBox(string theme) => TestApp.RunAsync(() =>
    {
        var box = new TextBox { PlaceholderText = "Search" };
        var window = new Window
        {
            Width = 300,
            Height = 100,
            Content = box,
            RequestedThemeVariant = theme == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var text = box.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Text == "Search" && block.IsEffectivelyVisible);
        var opacity = text.GetVisualAncestors().TakeWhile(visual => visual != box).Append(text).Aggregate(1.0, (all, visual) => all * visual.Opacity);
        var foreground = Assert.IsAssignableFrom<ISolidColorBrush>(text.Foreground).Color;
        var surface = Resource(window, "Brush.Surface.Input");
        var alpha = opacity * foreground.A / 255;
        var seen = Color.FromRgb(Mix(foreground.R, surface.R, alpha), Mix(foreground.G, surface.G, alpha), Mix(foreground.B, surface.B, alpha));

        var ratio = Contrast(seen, surface);

        Assert.True(ratio >= 4.5, $"{theme}: {ratio:0.00}:1, opacity {opacity} on {text.Name} of {text.TemplatedParent?.GetType().Name}, foreground {foreground}, on {surface}");
        window.Close();
        return Task.CompletedTask;
    });

    private static Color Resource(Window window, string key)
    {
        Assert.True(window.TryFindResource(key, window.ActualThemeVariant, out var value));
        return Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
    }

    private static byte Mix(byte over, byte under, double alpha) => (byte)Math.Round((over * alpha) + (under * (1 - alpha)));

    private static double Contrast(Color a, Color b)
    {
        var (first, second) = (Luminance(a), Luminance(b));
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }

    private static double Luminance(Color color)
    {
        static double Linear(byte channel)
        {
            var value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linear(color.R)) + (0.7152 * Linear(color.G)) + (0.0722 * Linear(color.B));
    }
}
