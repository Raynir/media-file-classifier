using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Ui.Commands;
using MediaFileClassifier.Ui.Guide;
using Microsoft.Extensions.DependencyInjection;

namespace MediaFileClassifier.Ui.Tests.Guide;

/// <summary>
/// Checks every topic of <c>Guide.resx</c> and its translations, so that a new topic only needs its three entries.
/// </summary>
public sealed partial class GuideContentTests
{
    // Commands that delete or remove something are never buttons in the guide (D1510).
    private static readonly string[] DestructiveCommands =
    [
        "collection.delete",
        "item.remove",
        "item.remove-from-collection",
        "item.remove-missing",
        "library.delete",
        "library.remove-missing",
        "library.undo-remove",
    ];

    // The languages the app is translated to. MFC-196 adds Russian texts; the checks already cover them.
    private static readonly string[] Translations = ["ru"];

    private static readonly IGuideTextSource Source = new ResourceGuideTextSource();

    [Fact]
    public void Catalog_Has32TopicsIn7Groups_WithRelatedTopics()
    {
        Assert.Equal(7, GuideCatalog.Groups.Count);
        Assert.Equal(32, GuideCatalog.Topics.Count);
        Assert.Equal(32, GuideCatalog.Topics.Select(topic => topic.Id).Distinct().Count());
        Assert.NotNull(GuideCatalog.Find(GuideCatalog.FirstTopic));
        Assert.All(GuideCatalog.Topics, topic =>
        {
            Assert.InRange(topic.Related.Length, 2, 4);
            Assert.All(topic.Related, related => Assert.True(related != topic.Id && GuideCatalog.Find(related) is not null, $"{topic.Id}: {related}"));
        });
        Assert.All(GuideCatalog.Groups, group => Assert.DoesNotContain("!", MediaFileClassifier.Ui.Localization.Localizer.Current.Get(group.TitleKey), StringComparison.Ordinal));
    }

    [Fact]
    public void EveryEntry_BelongsToATopicThatHasTitleSummaryAndBody()
    {
        var keys = Keys();

        Assert.Contains("add-files_Body", keys);
        Assert.All(keys, key =>
        {
            var id = key[..key.LastIndexOf('_')];
            Assert.True(GuideCatalog.Find(id) is not null, key);
            Assert.All(new[] { "_Title", "_Summary", "_Body" }, suffix => Assert.False(
                string.IsNullOrWhiteSpace(Source.FindEnglish(id + suffix)),
                id + suffix));
        });
    }

    [Fact]
    public async Task EveryCommandSettingsPageLinkAnchorAndPicture_Exists()
    {
        await using var app = TestServices.Build(fullStack: true);
        await TestApp.RunAsync(() =>
        {
            var commands = app.Services.GetRequiredService<CommandRegistry>();
            var problems = Listed().SelectMany(id => Problems(id, Source.FindEnglish(id + "_Body")!, commands)).ToList();

            Assert.Empty(problems);
        });
    }

    [Fact]
    public async Task EveryCommandThatDeletes_IsOnTheListOfThoseThatAreNeverButtons()
    {
        await using var app = TestServices.Build(fullStack: true);
        await TestApp.RunAsync(() =>
        {
            var unlisted = app.Services.GetRequiredService<CommandRegistry>().All
                .Where(command => Destructive().IsMatch(command.Id))
                .Select(command => command.Id)
                .Except(DestructiveCommands);

            Assert.Empty(unlisted);
        });
    }

    [Fact]
    public void Translations_HaveTheSameAnchorsCommandsAndPictures()
    {
        var problems = new List<string>();
        foreach (var language in Translations)
        {
            var culture = CultureInfo.GetCultureInfo(language);
            foreach (var id in Listed())
            {
                if (Source.FindTranslation(id + "_Body", culture) is { } body
                    && !Marks(body).SequenceEqual(Marks(Source.FindEnglish(id + "_Body")!)))
                {
                    problems.Add($"{language}: {id}");
                }
            }
        }

        Assert.Empty(problems);
    }

    [Theory]
    [InlineData("{command:library.nothing}", "command")]
    [InlineData("{command:library.delete}", "deletes")]
    [InlineData("{key:nothing.at-all}", "command")]
    [InlineData("{settings:nothing|x}", "settings page")]
    [InlineData("{topic:nothing|x}", "topic")]
    [InlineData("{topic:add-files#nothing|x}", "heading")]
    [InlineData("{picture:nothing|x}", "picture")]
    [InlineData("## No anchor", "anchor")]
    [InlineData("## One {#a}\n## Two {#a}", "twice")]
    [InlineData("Broken {command:library.add-folder", "damaged")]
    public async Task TheCheck_FindsABrokenBody(string body, string problem)
    {
        await using var app = TestServices.Build(fullStack: true);
        await TestApp.RunAsync(() =>
        {
            var problems = Problems("add-files", body, app.Services.GetRequiredService<CommandRegistry>());

            Assert.Contains(problems, found => found.Contains(problem, StringComparison.Ordinal));
        });
    }

    private static List<string> Keys()
    {
        var resources = new ResourceManager("MediaFileClassifier.Ui.Resources.Guide", typeof(ResourceGuideTextSource).Assembly);
        return [.. resources.GetResourceSet(CultureInfo.InvariantCulture, true, false)!.Cast<DictionaryEntry>().Select(entry => (string)entry.Key)];
    }

    private static IEnumerable<string> Listed() => GuideCatalog.Topics.Select(topic => topic.Id)
        .Where(id => Source.FindEnglish(id + "_Body") is not null);

    private static IEnumerable<GuideInline> Inlines(IEnumerable<GuideBlock> blocks) => blocks.SelectMany(block => block switch
    {
        GuideHeading heading => heading.Inlines,
        GuideParagraph paragraph => paragraph.Inlines,
        GuideList list => list.Items.SelectMany(item => item),
        _ => [],
    });

    // What a translation must keep: anchors, commands, links and pictures, in any order.
    private static IEnumerable<string> Marks(string body)
    {
        var blocks = GuideMarkup.Parse(body);
        return Inlines(blocks)
            .Select(piece => piece switch
            {
                GuideCommandButton button => button.Markup,
                GuideKeyTag tag => tag.Markup,
                GuideTopicLink link => $"topic {link.TopicId}#{link.Anchor}",
                GuideSettingsLink link => "settings " + link.Page,
                _ => null,
            })
            .Concat(blocks.Select(block => block switch
            {
                GuideHeading heading => "anchor " + heading.Anchor,
                GuidePicture picture => "picture " + picture.Name,
                _ => null,
            }))
            .OfType<string>()
            .Order(StringComparer.Ordinal);
    }

    private static List<string> Problems(string id, string body, CommandRegistry commands)
    {
        var blocks = GuideMarkup.Parse(body);
        var problems = new List<string>();
        var anchors = blocks.OfType<GuideHeading>().Select(heading => heading.Anchor).ToList();
        if (anchors.Contains(null))
        {
            problems.Add($"{id}: a heading without an anchor");
        }

        if (anchors.OfType<string>().Count() != anchors.OfType<string>().Distinct().Count())
        {
            problems.Add($"{id}: an anchor used twice");
        }

        foreach (var picture in blocks.OfType<GuidePicture>().Where(picture => !GuideCatalog.Pictures.Contains($"{id}/{picture.Name}")))
        {
            problems.Add($"{id}: unknown picture {picture.Name}");
        }

        foreach (var piece in Inlines(blocks))
        {
            switch (piece)
            {
                case GuideRun run when run.Text.AsSpan().IndexOfAny('{', '}') >= 0 || run.Text.Contains("**", StringComparison.Ordinal):
                    problems.Add($"{id}: damaged markup in \"{run.Text}\"");
                    break;
                case GuideCommandButton button when !commands.TryGet(button.CommandId, out _):
                    problems.Add($"{id}: unknown command {button.CommandId}");
                    break;
                case GuideCommandButton button when DestructiveCommands.Contains(button.CommandId):
                    problems.Add($"{id}: a button for a command that deletes, {button.CommandId}");
                    break;
                case GuideKeyTag tag when !commands.TryGet(tag.CommandId, out _):
                    problems.Add($"{id}: unknown command {tag.CommandId}");
                    break;
                case GuideSettingsLink link when !SettingCategories.All.Any(page => page.Equals(link.Page, StringComparison.OrdinalIgnoreCase)):
                    problems.Add($"{id}: unknown settings page {link.Page}");
                    break;
                case GuideTopicLink link when GuideCatalog.Find(link.TopicId) is null:
                    problems.Add($"{id}: unknown topic {link.TopicId}");
                    break;

                // A topic not written yet has no headings to check; its link shows as text until it is.
                case GuideTopicLink { Anchor: { } anchor } link:
                    var target = link.TopicId == id ? body : Source.FindEnglish(link.TopicId + "_Body");
                    if (target is not null && !GuideMarkup.Parse(target).OfType<GuideHeading>().Any(heading => heading.Anchor == anchor))
                    {
                        problems.Add($"{id}: unknown heading {link.TopicId}#{anchor}");
                    }

                    break;
            }
        }

        return problems;
    }

    [GeneratedRegex("[.-](remove|delete|trash|clear|empty|discard|forget|reset-library|undo-remove)(-|$)")]
    private static partial Regex Destructive();
}
