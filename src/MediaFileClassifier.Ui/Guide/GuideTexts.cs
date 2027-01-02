using System.Globalization;
using System.Resources;
using MediaFileClassifier.Ui.Localization;

namespace MediaFileClassifier.Ui.Guide;

/// <summary>Where the topics' texts come from.</summary>
public interface IGuideTextSource
{
    /// <summary>Finds an English text.</summary>
    /// <param name="key">Resource key.</param>
    /// <returns>The text, or <see langword="null"/>.</returns>
    string? FindEnglish(string key);

    /// <summary>Finds a translated text, without falling back to English.</summary>
    /// <param name="key">Resource key.</param>
    /// <param name="culture">The language.</param>
    /// <returns>The text, or <see langword="null"/>.</returns>
    string? FindTranslation(string key, CultureInfo culture);
}

/// <summary>The texts of <c>Guide.resx</c> and its translations.</summary>
public sealed class ResourceGuideTextSource : IGuideTextSource
{
    private readonly ResourceManager resources = new("MediaFileClassifier.Ui.Resources.Guide", typeof(ResourceGuideTextSource).Assembly);

    /// <inheritdoc />
    public string? FindEnglish(string key) => resources.GetString(key, CultureInfo.InvariantCulture);

    /// <inheritdoc />
    public string? FindTranslation(string key, CultureInfo culture)
    {
        for (var current = culture; !current.Equals(CultureInfo.InvariantCulture); current = current.Parent)
        {
            if (resources.GetResourceSet(current, createIfNotExists: true, tryParents: false)?.GetString(key) is { } text)
            {
                return text;
            }
        }

        return null;
    }
}

/// <summary>A topic as it shows now.</summary>
/// <param name="Id">The topic's ID.</param>
/// <param name="Title">Title.</param>
/// <param name="Summary">One to three sentences under the title.</param>
/// <param name="Blocks">The body.</param>
/// <param name="IsUntranslated">Whether it is in English because the user's language doesn't have it yet.</param>
public sealed record GuidePage(string Id, string Title, string Summary, IReadOnlyList<GuideBlock> Blocks, bool IsUntranslated);

/// <summary>
/// The topics in the language shown. A topic is translated as a whole (D1521), and pseudo-localization changes the
/// words but not the markup.
/// </summary>
public sealed class GuideTexts(IGuideTextSource source, Localizer localizer)
{
    /// <summary>Reads a topic.</summary>
    /// <param name="id">The topic's ID.</param>
    /// <returns>The topic, or <see langword="null"/> when it has no English text yet.</returns>
    public GuidePage? Find(string id)
    {
        if (GuideCatalog.Find(id) is null
            || source.FindEnglish(id + "_Title") is not { } title
            || source.FindEnglish(id + "_Body") is not { } body)
        {
            return null;
        }

        var summary = source.FindEnglish(id + "_Summary") ?? string.Empty;
        var culture = localizer.Culture ?? CultureInfo.CurrentUICulture;
        var untranslated = false;
        if (culture.TwoLetterISOLanguageName is not ("en" or "iv"))
        {
            if (source.FindTranslation(id + "_Body", culture) is { } translatedBody)
            {
                body = translatedBody;
                title = source.FindTranslation(id + "_Title", culture) ?? title;
                summary = source.FindTranslation(id + "_Summary", culture) ?? summary;
            }
            else
            {
                untranslated = true;
            }
        }

        var blocks = GuideMarkup.Parse(body);
        if (localizer.IsPseudoLocalized)
        {
            title = PseudoLocalizer.Transform(title);
            summary = PseudoLocalizer.Transform(summary);
            blocks = [.. blocks.Select(Pseudo)];
        }

        return new GuidePage(id, title, summary, blocks, untranslated);
    }

    private static GuideBlock Pseudo(GuideBlock block) => block switch
    {
        GuideHeading heading => heading with { Inlines = Pseudo(heading.Inlines) },
        GuideParagraph paragraph => paragraph with { Inlines = Pseudo(paragraph.Inlines) },
        GuideList list => list with { Items = [.. list.Items.Select(Pseudo)] },
        GuidePicture picture => picture with
        {
            Caption = PseudoLocalizer.Transform(picture.Caption),
            Description = PseudoLocalizer.Transform(picture.Description),
        },
        _ => block,
    };

    // The brackets and the padding go around the whole line, the accents on every word of it.
    private static IReadOnlyList<GuideInline> Pseudo(IReadOnlyList<GuideInline> line)
    {
        var length = line.Sum(piece => piece switch
        {
            GuideRun run => run.Text.Length,
            GuideTopicLink link => link.Text.Length,
            GuideSettingsLink link => link.Text.Length,
            _ => 0,
        });
        return
        [
            new GuideRun("["),
            .. line.Select(piece => piece switch
            {
                GuideRun run => run with { Text = PseudoLocalizer.Accent(run.Text) },
                GuideTopicLink link => link with { Text = PseudoLocalizer.Accent(link.Text) },
                GuideSettingsLink link => link with { Text = PseudoLocalizer.Accent(link.Text) },
                _ => piece,
            }),
            new GuideRun(PseudoLocalizer.Pad(length) + "]"),
        ];
    }
}
