using System.Xml.Linq;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Sidecars;
using MediaFileClassifier.Infrastructure.Media.Sidecars;

namespace MediaFileClassifier.Infrastructure.Tests.Media.Sidecars;

/// <summary>
/// Tests for <see cref="XmpMerger"/>.
/// </summary>
public sealed class XmpMergerTests
{
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";

    [Fact]
    public void Merge_EmptyDocument_WritesTheFormsXmpAsksFor()
    {
        var document = XmpMerger.CreateEmpty();

        var changed = XmpMerger.Merge(document, new SidecarUpdate
        {
            Title = SidecarText.Set("A <b> & c"),
            Description = SidecarText.Set("Line 1\r\nLine 2"),
            Tags = Tags("beach", "sun set"),
        });

        Assert.True(changed);
        var title = Assert.Single(Items(document, "title", "Alt"));
        Assert.Equal(("x-default", "A <b> & c"), ((string?)title.Attribute(XNamespace.Xml + "lang"), title.Value));
        Assert.Equal("Line 1\nLine 2", Assert.Single(Items(document, "description", "Alt")).Value);
        Assert.Equal(["beach", "sun set"], Items(document, "subject", "Bag").Select(item => item.Value));
        Assert.Contains("\n   <dc:title>\n    <rdf:Alt>\n     <rdf:li xml:lang=\"x-default\">", document.ToString(SaveOptions.DisableFormatting).ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void Merge_Twice_ChangesNothingTheSecondTime()
    {
        var update = new SidecarUpdate { Title = SidecarText.Set("T"), Description = SidecarText.Set("D"), Tags = Tags("a"), RemovedTags = Tags("b") };
        foreach (var source in new[] { ToolSidecars.Darktable, ToolSidecars.DigiKam, ToolSidecars.Lightroom })
        {
            var document = Load(source);

            Assert.True(XmpMerger.Merge(document, update));
            Assert.False(XmpMerger.Merge(document, update));
        }
    }

    [Theory]
    [InlineData("<dc:title><rdf:Alt><rdf:li xml:lang='x-default'>Old</rdf:li><rdf:li xml:lang='de'>Alt</rdf:li></rdf:Alt></dc:title>", "x-default=New de=Alt")]
    [InlineData("<dc:title><rdf:Alt><rdf:li xml:lang='x-default'>Old</rdf:li><rdf:li xml:lang='en-US'>Old</rdf:li></rdf:Alt></dc:title>", "x-default=New en-US=New")]
    [InlineData("<dc:title><rdf:Alt><rdf:li xml:lang='de'>Alt</rdf:li></rdf:Alt></dc:title>", "x-default=New de=Alt")]
    [InlineData("<dc:title><rdf:Bag><rdf:li>Old</rdf:li></rdf:Bag></dc:title>", "x-default=New")]
    [InlineData("<dc:title xml:lang='en'>Old</dc:title>", "x-default=New")]
    [InlineData("<dc:title/>", "x-default=New")]
    [InlineData("<dc:title><rdf:Alt/></dc:title>", "x-default=New")]
    [InlineData("<dc:title><rdf:Alt><rdf:li xml:lang='x-default' rdf:parseType='Resource'><rdf:value>Old</rdf:value></rdf:li></rdf:Alt></dc:title>", "x-default=New")]
    public void Merge_SetsTheTitle_InEveryFormItCanHave(string property, string expected)
    {
        var document = Load(Wrap(property));

        XmpMerger.Merge(document, new SidecarUpdate { Title = SidecarText.Set("New") });

        Assert.Equal(expected, string.Join(' ', Items(document, "title", "Alt").Select(item => $"{(string?)item.Attribute(XNamespace.Xml + "lang")}={item.Value}")));
    }

    [Fact]
    public void Merge_TitleAsAttribute_BecomesAnElement()
    {
        var document = Load(Wrap(string.Empty, "dc:title='Old' dc:format='image/jpeg'"));

        XmpMerger.Merge(document, new SidecarUpdate { Title = SidecarText.Set("New") });

        Assert.Equal("New", Assert.Single(Items(document, "title", "Alt")).Value);
        Assert.Null(Description(document).Attribute(Dc + "title"));
        Assert.Equal("image/jpeg", (string?)Description(document).Attribute(Dc + "format"));
    }

    [Theory]
    [InlineData("<dc:title><rdf:Alt><rdf:li xml:lang='x-default'>Old</rdf:li><rdf:li xml:lang='de'>Alt</rdf:li></rdf:Alt></dc:title>", "")]
    [InlineData("", "dc:title='Old'")]
    public void Merge_Clear_RemovesTheTitle_AndKeepOnlyLeavesIt(string property, string attributes)
    {
        var document = Load(Wrap(property, attributes));

        Assert.False(XmpMerger.Merge(document, new SidecarUpdate()));
        Assert.True(XmpMerger.Merge(document, new SidecarUpdate { Title = SidecarText.Clear }));

        Assert.DoesNotContain("title", document.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<dc:subject><rdf:Bag><rdf:li>keep</rdf:li><rdf:li>gone</rdf:li></rdf:Bag></dc:subject>", "new", "gone", "keep new")]
    [InlineData("<dc:subject><rdf:Seq><rdf:li>keep</rdf:li></rdf:Seq></dc:subject>", "KEEP", "", "keep")]
    [InlineData("<dc:subject><rdf:Bag><rdf:li>beach</rdf:li></rdf:Bag></dc:subject>", "Beach", "beach", "Beach")]
    [InlineData("<dc:subject><rdf:Bag><rdf:li>beach</rdf:li><rdf:li>sun</rdf:li></rdf:Bag></dc:subject>", "beach", "Beach", "beach sun")]
    [InlineData("<dc:subject>keep</dc:subject>", "new", "", "keep new")]
    [InlineData("<dc:subject><rdf:Bag><rdf:li>a</rdf:li></rdf:Bag></dc:subject></rdf:Description><rdf:Description><dc:subject><rdf:Bag><rdf:li>b</rdf:li><rdf:li>gone</rdf:li></rdf:Bag></dc:subject>", "b new", "gone", "a new b")]
    [InlineData("", "", "gone", "")]
    [InlineData("<dc:subject><rdf:Bag><rdf:li>gone</rdf:li></rdf:Bag></dc:subject>", "", "gone", "")]
    public void Merge_Tags_AddsOurs_RemovesOurs_KeepsTheRest(string property, string tags, string removed, string expected)
    {
        var document = Load(Wrap(property));

        XmpMerger.Merge(document, new SidecarUpdate { Tags = Tags(Split(tags)), RemovedTags = Tags(Split(removed)) });

        Assert.Equal(expected, string.Join(' ', document.Descendants(Dc + "subject").Descendants(Rdf + "li").Select(item => item.Value)));
        Assert.Equal(expected.Length > 0, document.Descendants(Dc + "subject").Any());
    }

    [Fact]
    public void Merge_NoDescriptionBlock_AddsOne()
    {
        var document = Load("<rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'/>");

        Assert.True(XmpMerger.Merge(document, new SidecarUpdate { Tags = Tags("a") }));

        Assert.Equal(string.Empty, (string?)Description(document).Attribute(Rdf + "about"));
        Assert.Equal("a", Assert.Single(Items(document, "subject", "Bag")).Value);
    }

    [Fact]
    public void Merge_CharactersXmlCannotHold_AreLeftOut()
    {
        var document = XmpMerger.CreateEmpty();

        XmpMerger.Merge(document, new SidecarUpdate { Title = SidecarText.Set("a\u0001b\ud83d\ude00\ud83d"), Tags = Tags("\u0002", "c\u0003") });

        Assert.Equal("ab\ud83d\ude00", Assert.Single(Items(document, "title", "Alt")).Value);
        Assert.Equal("c", Assert.Single(Items(document, "subject", "Bag")).Value);
    }

    [Fact]
    public void Merge_RemovedTag_IsCleanedLikeAWrittenOne()
    {
        var document = Load(Wrap("<dc:subject><rdf:Bag><rdf:li>c</rdf:li><rdf:li>d</rdf:li></rdf:Bag></dc:subject>"));

        Assert.True(XmpMerger.Merge(document, new SidecarUpdate { RemovedTags = Tags("c\u0003") }));

        Assert.Equal("d", Assert.Single(Items(document, "subject", "Bag")).Value);
    }

    [Theory]
    [InlineData("<rdf:li rdf:value='b' dc:q='2'/>")]
    [InlineData("<rdf:li><rdf:Description rdf:value='b' dc:q='2'/></rdf:li>")]
    [InlineData("<rdf:li rdf:parseType='Resource'><rdf:value>b</rdf:value><dc:q>2</dc:q></rdf:li>")]
    public void Merge_TagWithQualifiers_IsRecognized(string item)
    {
        var source = Wrap($"<dc:subject><rdf:Bag>{item}<rdf:li>keep</rdf:li></rdf:Bag></dc:subject>");

        Assert.False(XmpMerger.Merge(Load(source), new SidecarUpdate { Tags = Tags("b") }));
        var document = Load(source);
        Assert.True(XmpMerger.Merge(document, new SidecarUpdate { RemovedTags = Tags("b") }));
        Assert.Equal("keep", Assert.Single(Items(document, "subject", "Bag")).Value);
    }

    [Fact]
    public void Merge_TitleWithAQualifierBlock_KeepsTheQualifier()
    {
        var document = Load(Wrap("<dc:title><rdf:Alt><rdf:li xml:lang='x-default'><rdf:Description rdf:value='Old' dc:q='2'/></rdf:li></rdf:Alt></dc:title>"));

        XmpMerger.Merge(document, new SidecarUpdate { Title = SidecarText.Set("New") });

        var block = Assert.Single(Items(document, "title", "Alt")).Element(Rdf + "Description")!;
        Assert.Equal(("New", "2"), ((string?)block.Attribute(Rdf + "value"), (string?)block.Attribute(Dc + "q")));
    }

    [Fact]
    public void Merge_TitleOnly_DoesNotReadTheTags()
    {
        var document = Load(Wrap("<dc:subject rdf:parseType='Resource'><rdf:value><rdf:Bag><rdf:li>a</rdf:li></rdf:Bag></rdf:value></dc:subject>"));

        Assert.True(XmpMerger.Merge(document, new SidecarUpdate { Title = SidecarText.Set("New") }));
    }

    [Theory]
    [InlineData("<svg/>")]
    [InlineData("<x:xmpmeta xmlns:x='adobe:ns:meta/'/>")]
    public void Merge_NotXmp_Throws(string source) =>
        Assert.Throws<InvalidDataException>(() => XmpMerger.Merge(Load(source), new SidecarUpdate { Tags = Tags("a") }));

    [Fact]
    public void Merge_UnknownShapeOfAManagedField_Throws() =>
        Assert.Throws<InvalidDataException>(() => XmpMerger.Merge(Load(Wrap("<dc:title><dc:odd/></dc:title>")), new SidecarUpdate { Title = SidecarText.Set("New") }));

    private static string[] Split(string words) => words.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static TagName[] Tags(params string[] names) => [.. names.Select(TagName.From)];

    private static XDocument Load(string source) => XDocument.Parse(source, LoadOptions.PreserveWhitespace);

    private static XElement Description(XDocument document) => document.Descendants(Rdf + "Description").First();

    private static IEnumerable<XElement> Items(XDocument document, string field, string array) =>
        document.Descendants(Dc + field).Elements(Rdf + array).Elements(Rdf + "li");

    private static string Wrap(string property, string attributes = "") =>
        $"<rdf:RDF xmlns:rdf='{Rdf}' xmlns:dc='{Dc}'><rdf:Description rdf:about='' {attributes}>{property}</rdf:Description></rdf:RDF>";
}
