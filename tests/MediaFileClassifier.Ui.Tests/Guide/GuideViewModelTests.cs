using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Guide;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Guide;

public sealed class GuideViewModelTests
{
    [Fact]
    public Task TheList_HasOnlyTopicsWithAText_AndOnlyTheirGroups() => WithRig(rig =>
    {
        var model = rig.Model;
        model.Start(null, null);

        Assert.Equal(["Files and libraries", "Find"], model.Groups.Select(group => group.Title));
        Assert.Equal(["add-files", "libraries"], model.Groups[0].Children.Select(node => node.TopicId));
        Assert.Equal("add-files", model.Page?.Id);
        Assert.Equal("add-files", model.SelectedNode?.TopicId);
        Assert.True(model.Groups[0].IsExpanded);
        Assert.False(model.Groups[1].IsExpanded);
    });

    [Theory]
    [InlineData("search", "search")]
    [InlineData("nothing", "add-files")]
    [InlineData("settings", "add-files")]
    public Task Start_ShowsTheRememberedTopic_OrTheFirst(string remembered, string shown) => WithRig(rig =>
    {
        rig.Model.Start(remembered, null);

        Assert.Equal(shown, rig.Model.Page?.Id);
        Assert.True(rig.Model.Groups.Single(group => group.Children.Any(node => node.TopicId == shown)).IsExpanded);
    });

    [Fact]
    public Task BackAndForward_GoThroughVisitedTopics_WithTheirScrollPosition() => WithRig(rig =>
    {
        var model = rig.Model;
        var offsets = new List<double>();
        model.ScrollRequested += scroll => offsets.Add(scroll.Offset);
        model.Start(null, null);
        Assert.False(model.GoBackCommand.CanExecute(null));

        model.ReadOffset = () => 120;
        model.Open("search");
        model.Open("nothing-of-the-kind");
        model.ReadOffset = () => 40;
        model.GoBackCommand.Execute(null);

        Assert.Equal("add-files", model.Page?.Id);
        Assert.Equal(120, offsets[^1]);
        Assert.False(model.GoBackCommand.CanExecute(null));
        model.GoForwardCommand.Execute(null);
        Assert.Equal("search", model.Page?.Id);
        Assert.Equal(40, offsets[^1]);

        model.GoBackCommand.Execute(null);
        model.Open("libraries");
        Assert.False(model.GoForwardCommand.CanExecute(null));
    });

    [Fact]
    public Task RelatedAndNeighbouringTopics_AreOnlyThoseWithAText() => WithRig(rig =>
    {
        var model = rig.Model;
        model.Start("add-files", null);

        Assert.Equal(["libraries"], model.Related.Select(topic => topic.TopicId));
        Assert.Null(model.Previous);
        Assert.Equal("libraries", model.Next?.TopicId);
        model.Open("search");
        Assert.Equal("libraries", model.Previous?.TopicId);
        Assert.Null(model.Next);
    });

    [Theory]
    [InlineData("libraries", "libraries", null)]
    [InlineData("DROP", "add-files", "drag-and-drop")]
    [InlineData("red TRAM", "search", "words")]
    [InlineData("поиск", "libraries", "backups")]
    [InlineData("folder never", "add-files", "add-folder")]
    [InlineData("folder…", "add-files", "add-folder")]
    public Task Search_FindsAllTheWords_AtTheirHeading(string query, string topic, string? anchor) => WithRig(rig =>
    {
        rig.Model.SearchText = query;

        var result = rig.Model.Results[0];
        Assert.Equal(topic, result.TopicId);
        if (query != "folder never")
        {
            Assert.Equal(anchor, result.Anchor);
        }

        Assert.Equal("1 topic", rig.Model.ResultCountText);
    });

    [Fact]
    public Task Search_PutsTitleMatchesFirst_ThenHeadings_ThenText() => WithRig(
        rig =>
        {
            rig.Model.SearchText = "tram";

            Assert.Equal(["libraries", "search", "add-files"], rig.Model.Results.Select(result => result.TopicId));
            Assert.Equal("3 topics", rig.Model.ResultCountText);
        },
        new FakeGuideTexts()
            .Add("add-files", "Add folders", "## One {#one}\nA tram.")
            .Add("libraries", "Tram libraries", "## Two {#two}\nText.")
            .Add("search", "Search", "## Trams {#trams}\nText."));

    [Fact]
    public Task Search_ThatFindsNothing_SaysSo_AndClearingBringsTheListBack() => WithRig(rig =>
    {
        var model = rig.Model;
        model.SearchText = "hologram";

        Assert.True(model.HasNoResults);
        Assert.False(model.HasResults);
        Assert.Equal("Nothing found for “hologram”", model.NothingFoundText);
        model.ClearSearchCommand.Execute(null);
        Assert.False(model.IsSearching);
        Assert.False(model.HasNoResults);
    });

    [Fact]
    public void Search_CutsALongLineAroundTheMatch()
    {
        var page = new GuidePage("add-files", "Title", "Summary", GuideMarkup.Parse(new string('a', 200) + " needle " + new string('b', 200)), false);

        var line = Assert.Single(GuideSearch.Find([page], "needle", _ => null)).Line;

        Assert.Contains("needle", line, StringComparison.Ordinal);
        Assert.StartsWith("…", line, StringComparison.Ordinal);
        Assert.True(line.Length <= 122);
    }

    [Fact]
    public Task ATopicWithoutATranslation_ShowsInEnglish_AsAWhole()
    {
        var source = FakeGuideTexts.Sample();
        source.Russian["add-files_Body"] = "## Добавить папку {#add-folder}\nТекст.";
        source.Russian["add-files_Title"] = "Добавьте папки";
        source.Russian["search_Title"] = "Только название";
        return WithRig(
            rig =>
            {
                var model = rig.Model;
                model.Start("add-files", null);
                Assert.Equal("Добавьте папки", model.Page?.Title);
                Assert.False(model.Page?.IsUntranslated);

                model.Open("search");
                Assert.Equal("Search by description", model.Page?.Title);
                Assert.True(model.Page?.IsUntranslated);

                rig.Localizer.Culture = System.Globalization.CultureInfo.GetCultureInfo("en-GB");
                Assert.False(model.Page?.IsUntranslated);
            },
            source,
            "ru-RU");
    }

    [Fact]
    public Task PseudoLocalization_ChangesTheWordsButNotTheMarkup() => WithRig(rig =>
    {
        var model = rig.Model;
        model.Start("add-files", null);
        rig.Localizer.IsPseudoLocalized = true;

        var page = model.Page!;
        Assert.StartsWith("[Åðð ", page.Title, StringComparison.Ordinal);
        var heading = page.Blocks.OfType<GuideHeading>().First();
        Assert.Equal("add-folder", heading.Anchor);
        var pieces = page.Blocks.OfType<GuideList>().Single().Items[0];
        Assert.Contains(pieces, piece => piece is GuideCommandButton { CommandId: "library.add-folder" });
        Assert.Equal(new GuideRun("["), pieces[0]);
        Assert.Equal("main", page.Blocks.OfType<GuidePicture>().Single().Name);
    });

    private static async Task WithRig(Action<GuideRig> test, IGuideTextSource? source = null, string culture = "en")
    {
        await using var app = TestServices.Build(fullStack: true);
        await TestApp.RunAsync(() => test(GuideRig.Create(
            app.Services.GetRequiredService<CommandRegistry>(),
            source,
            GuideRig.NewLocalizer(culture))));
    }
}
