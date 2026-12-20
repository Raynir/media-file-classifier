using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using MediaFileClassifier.Ui.Controls;

namespace MediaFileClassifier.Ui.Tests.Controls;

/// <summary>
/// Tests for <see cref="HighlightedText"/> and <see cref="SelectableHighlightedText"/> (MFC-1171): matched terms become
/// highlighted SemiBold runs in the theme's colour, the rest stays plain.
/// </summary>
public sealed class HighlightedTextTests
{
    [Fact]
    public Task MatchedTerms_BecomeHighlightedBoldRuns() => Show(() => new HighlightedText(), (window, text) =>
    {
        text.Source = "We watched the sunset today";
        text.Terms = ["sunset"];

        var runs = Runs(text);

        Assert.Equal(["We watched the ", "sunset", " today"], runs.Select(run => run.Text));
        Assert.Null(runs[0].Background);
        Assert.Equal(FontWeight.SemiBold, runs[1].FontWeight);
        Assert.Equal(Color.Parse("#5C4A00"), ((ISolidColorBrush)runs[1].Background!).Color);
        Assert.Null(runs[2].Background);
    });

    [Fact]
    public Task LightTheme_UsesTheLightHighlight() => Show(() => new HighlightedText(), (window, text) =>
    {
        window.RequestedThemeVariant = ThemeVariant.Light;
        Dispatcher.UIThread.RunJobs();
        text.Source = "sunset";
        text.Terms = ["Sunset"];

        Assert.Equal(Color.Parse("#FFE58F"), ((ISolidColorBrush)Runs(text).Single().Background!).Color);
    });

    [Fact]
    public Task SwitchingTheTheme_RecolorsTheRuns() => Show(() => new HighlightedText(), (window, text) =>
    {
        text.Source = "sunset";
        text.Terms = ["sunset"];
        Assert.Equal(Color.Parse("#5C4A00"), ((ISolidColorBrush)Runs(text).Single().Background!).Color);

        window.RequestedThemeVariant = ThemeVariant.Light;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(Color.Parse("#FFE58F"), ((ISolidColorBrush)Runs(text).Single().Background!).Color);
    });

    [Fact]
    public Task ChangingTheTerms_RebuildsTheRuns() => Show(() => new HighlightedText(), (window, text) =>
    {
        text.Source = "red car";
        text.Terms = ["red"];
        Assert.Equal(["red", " car"], Runs(text).Select(run => run.Text));

        text.Terms = ["car"];

        Assert.Equal(["red ", "car"], Runs(text).Select(run => run.Text));
    });

    [Fact]
    public Task NoTerms_ShowsTheWholeTextPlain() => Show(() => new HighlightedText(), (window, text) =>
    {
        text.Source = "Закат на пляже";
        text.Terms = [];

        var run = Runs(text).Single();
        Assert.Equal("Закат на пляже", run.Text);
        Assert.Null(run.Background);
    });

    [Fact]
    public Task NoSource_ShowsNothing() => Show(() => new HighlightedText(), (window, text) =>
    {
        text.Source = "text";
        text.Terms = ["text"];
        text.Source = null;

        Assert.Empty(Runs(text));
    });

    [Fact]
    public Task CyrillicTerm_IsFoundInAnyCase() => Show(() => new HighlightedText(), (window, text) =>
    {
        text.Source = "Закат на пляже";
        text.Terms = ["ПЛЯЖЕ"];

        Assert.Equal(["Закат на ", "пляже"], Runs(text).Select(run => run.Text));
        Assert.NotNull(Runs(text)[1].Background);
    });

    [Fact]
    public Task SelectableVariant_HighlightsTheSameWay() => Show(() => new SelectableHighlightedText(), (window, text) =>
    {
        text.Source = "We watched the sunset";
        text.Terms = ["sunset"];

        var runs = Runs(text);
        Assert.Equal(["We watched the ", "sunset"], runs.Select(run => run.Text));
        Assert.NotNull(runs[1].Background);
        Assert.IsAssignableFrom<SelectableTextBlock>(text);
    });

    private static List<Run> Runs(TextBlock text) => text.Inlines!.OfType<Run>().ToList();

    private static Task Show<T>(Func<T> create, Action<Window, T> test)
        where T : TextBlock => TestApp.RunAsync(() =>
    {
        var text = create();
        var window = new Window { Width = 400, Height = 200, Content = text, RequestedThemeVariant = ThemeVariant.Dark };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            test(window, text);
        }
        finally
        {
            window.Close();
        }
    });
}
