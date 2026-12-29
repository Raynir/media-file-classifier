using System.Xml;
using System.Xml.Linq;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Sidecars;

namespace MediaFileClassifier.Infrastructure.Media.Sidecars;

/// <summary>
/// Changes the managed Dublin Core fields of an XMP document and nothing else (E07-S10-T01). It accepts the RDF
/// spellings other tools use: a property as an element or an attribute, any array kind, and several Description blocks.
/// </summary>
internal static class XmpMerger
{
    private const string DefaultLanguage = "x-default";

    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Meta = "adobe:ns:meta/";
    private static readonly XName Language = XNamespace.Xml + "lang";

    /// <summary>
    /// Creates an XMP document without properties.
    /// </summary>
    /// <returns>The document.</returns>
    public static XDocument CreateEmpty() => XDocument.Parse(
        $"""
        <?xml version="1.0" encoding="utf-8"?>
        <x:xmpmeta xmlns:x="{Meta}">
         <rdf:RDF xmlns:rdf="{Rdf}">
          <rdf:Description rdf:about="" xmlns:dc="{Dc}"/>
         </rdf:RDF>
        </x:xmpmeta>

        """.ReplaceLineEndings("\n"),
        LoadOptions.PreserveWhitespace);

    /// <summary>
    /// Merges the changes into the document.
    /// </summary>
    /// <param name="document">The document, loaded with its whitespace.</param>
    /// <param name="update">The changes.</param>
    /// <returns>Whether the document changed.</returns>
    /// <exception cref="InvalidDataException">The document isn't XMP, or a managed field has a shape XMP doesn't allow.</exception>
    public static bool Merge(XDocument document, SidecarUpdate update)
    {
        var rdf = FindRdf(document);
        var original = new XDocument(document);

        MergeText(rdf, Dc + "title", update.Title);
        MergeText(rdf, Dc + "description", update.Description);
        MergeTags(rdf, update);

        return !XNode.DeepEquals(original, document);
    }

    /// <summary>
    /// Reads the values the app knows.
    /// </summary>
    /// <param name="document">The sidecar.</param>
    /// <param name="path">Where it was read from.</param>
    /// <returns>The values.</returns>
    /// <exception cref="InvalidDataException">The document isn't XMP, or a value has a shape XMP doesn't allow.</exception>
    public static SidecarReadResult Read(XDocument document, string path)
    {
        var rdf = FindRdf(document);
        var subject = Dc + "subject";
        return new SidecarReadResult(SidecarReadStatus.Read, path)
        {
            Title = ReadText(rdf, Dc + "title"),
            Description = ReadText(rdf, Dc + "description"),
            Keywords =
            [
                .. FindElements(rdf, subject).SelectMany(ReadTags)
                    .Concat(FindAttributes(rdf, subject).SelectMany(attribute => ToTag(attribute.Value)))
                    .Distinct()
                    .Select(tag => tag.Value),
            ],
        };
    }

    private static XElement FindRdf(XDocument document)
    {
        var root = document.Root;
        if (root?.Name == Rdf + "RDF")
        {
            return root;
        }

        return (root?.Name.Namespace == Meta ? root.Element(Rdf + "RDF") : null)
            ?? throw new InvalidDataException("The file is XML, but not XMP.");
    }

    private static void MergeText(XElement rdf, XName name, SidecarText change)
    {
        if (change.Value is null)
        {
            return;
        }

        var elements = FindElements(rdf, name);
        var attributes = FindAttributes(rdf, name);
        if (change == SidecarText.Clear)
        {
            elements.ForEach(RemoveWithIndent);
            attributes.ForEach(attribute => attribute.Remove());
            return;
        }

        var value = Clean(change.Value);
        if (string.IsNullOrWhiteSpace(value) || (elements.Count == 0 && attributes.Count == 1 && attributes[0].Value == value))
        {
            return;
        }

        attributes.ForEach(attribute => attribute.Remove());
        if (elements.Count == 0)
        {
            elements.Add(AddProperty(rdf, name));
        }

        // XMP allows a property once; if a broken file has it twice, no reader may find the old value.
        elements.ForEach(element => SetText(element, value));
    }

    // The text that SetText would replace; without a default one, the first language is it (XMP specification).
    private static string? ReadText(XElement rdf, XName name) =>
        FindElements(rdf, name)
            .Select(property => FindArray(property) is { } array
                ? array.Elements(Rdf + "li").ToList() is { Count: > 0 } items ? GetText(FindDefault(items) ?? items[0]) : null
                : property.Value)
            .Concat(FindAttributes(rdf, name).Select(attribute => attribute.Value))
            .FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));

    private static XElement? FindDefault(List<XElement> items) =>
        items.Find(item => string.Equals((string?)item.Attribute(Language), DefaultLanguage, StringComparison.OrdinalIgnoreCase))
            ?? items.Find(item => item.Attribute(Language) is null);

    private static void SetText(XElement property, string value)
    {
        if (FindArray(property) is not { } array)
        {
            if (property.Value != value)
            {
                Reset(property);
                AddItem(AppendIndented(property, new XElement(Rdf + "Alt")), value, DefaultLanguage);
            }

            return;
        }

        array.Name = Rdf + "Alt";
        var items = array.Elements(Rdf + "li").ToList();
        var defaultItem = FindDefault(items);
        if (defaultItem is null)
        {
            AddItem(array, value, DefaultLanguage, first: true);
            return;
        }

        if (defaultItem.Attribute(Language) is null)
        {
            defaultItem.SetAttributeValue(Language, DefaultLanguage);
        }

        // The XMP specification: a language with the same text as the default is a copy of it, so it changes along.
        var old = GetText(defaultItem);
        foreach (var item in items.Where(item => item == defaultItem || GetText(item) == old))
        {
            var holder = FindTextHolder(item) ?? throw new InvalidDataException("A text of the sidecar has an unknown shape.");
            if (holder is XAttribute attribute)
            {
                attribute.Value = value;
            }
            else if (holder is XElement element && element.Value != value)
            {
                element.Value = value;
            }
        }
    }

    private static void MergeTags(XElement rdf, SidecarUpdate update)
    {
        if (update.Tags.Count == 0 && update.RemovedTags.Count == 0)
        {
            return;
        }

        var tags = CleanTags(update.Tags);
        var removals = CleanTags(update.RemovedTags);
        var name = Dc + "subject";
        var elements = FindElements(rdf, name);
        var attributes = FindAttributes(rdf, name);
        var existing = elements.SelectMany(ReadTags).Concat(attributes.SelectMany(attribute => ToTag(attribute.Value))).ToList();

        var removed = existing.Where(IsRemoved).ToHashSet();
        var added = tags.Where(tag => !existing.Exists(other => other == tag && !IsRemoved(other))).ToList();
        if (removed.Count == 0 && added.Count == 0)
        {
            return;
        }

        if (elements.Count == 0)
        {
            elements.Add(AddProperty(rdf, name));
        }

        var arrays = elements.ConvertAll(ToArray);
        foreach (var attribute in attributes)
        {
            ToTag(attribute.Value).ToList().ForEach(tag => AddItem(arrays[0], tag.Value));
            attribute.Remove();
        }

        foreach (var item in arrays.SelectMany(array => array.Elements(Rdf + "li")).ToList())
        {
            if (ToTag(GetText(item)).Any(IsRemoved))
            {
                RemoveWithIndent(item);
            }
        }

        added.ForEach(tag => AddItem(arrays[0], tag.Value));
        elements.Where(element => !FindArray(element)!.HasElements).ToList().ForEach(RemoveWithIndent);

        // The same tag in another case is a respelling only when the caller removed the old spelling.
        bool IsRemoved(TagName tag) =>
            removals.Contains(tag) && !tags.Exists(kept => string.Equals(kept.Value, tag.Value, StringComparison.Ordinal));
    }

    private static List<TagName> CleanTags(IEnumerable<TagName> tags) =>
        [.. tags.SelectMany(tag => ToTag(Clean(tag.Value))).Distinct()];

    private static IEnumerable<TagName> ReadTags(XElement property) =>
        FindArray(property) is { } array ? array.Elements(Rdf + "li").SelectMany(item => ToTag(GetText(item))) : ToTag(property.Value);

    private static IEnumerable<TagName> ToTag(string? text) => string.IsNullOrWhiteSpace(text) ? [] : [TagName.From(text)];

    private static XElement ToArray(XElement property)
    {
        if (FindArray(property) is { } array)
        {
            return array;
        }

        var tags = ToTag(property.Value).ToList();
        Reset(property);
        array = AppendIndented(property, new XElement(Rdf + "Bag"));
        tags.ForEach(tag => AddItem(array, tag.Value));
        return array;
    }

    private static List<XElement> FindElements(XElement rdf, XName name) =>
        [.. rdf.Elements(Rdf + "Description").Elements(name)];

    private static List<XAttribute> FindAttributes(XElement rdf, XName name) =>
        [.. rdf.Elements(Rdf + "Description").Attributes(name)];

    // Null for a property that is plain text or empty.
    private static XElement? FindArray(XElement property)
    {
        var children = property.Elements().ToList();
        if (children.Count == 0)
        {
            return null;
        }

        return children.Count == 1 && (children[0].Name == Rdf + "Alt" || children[0].Name == Rdf + "Bag" || children[0].Name == Rdf + "Seq")
            ? children[0]
            : throw new InvalidDataException($"The sidecar's {property.Name.LocalName} has an unknown shape.");
    }

    private static string? GetText(XElement item) => FindTextHolder(item) switch
    {
        XAttribute attribute => attribute.Value,
        XElement element => element.Value,
        _ => null,
    };

    // An item with qualifiers keeps its text in rdf:value, an element or an attribute, of the item or of a block inside it.
    private static XObject? FindTextHolder(XElement item)
    {
        var value = Rdf + "value";
        var block = item.Element(Rdf + "Description");
        XObject?[] holders = [item.Element(value), item.Attribute(value), block?.Element(value), block?.Attribute(value)];
        return Array.Find(holders, holder => holder is not null) ?? (item.HasElements ? null : item);
    }

    private static XElement AddProperty(XElement rdf, XName name)
    {
        // Lightroom writes one block per schema, so the block that already knows Dublin Core comes first.
        var description = rdf.Elements(Rdf + "Description").FirstOrDefault(block => block.GetPrefixOfNamespace(Dc) is not null)
            ?? rdf.Element(Rdf + "Description")
            ?? AppendIndented(rdf, new XElement(Rdf + "Description", new XAttribute(Rdf + "about", string.Empty)));
        if (description.GetPrefixOfNamespace(Dc) is null && description.GetNamespaceOfPrefix("dc") is null)
        {
            description.Add(new XAttribute(XNamespace.Xmlns + "dc", Dc.NamespaceName));
        }

        return AppendIndented(description, new XElement(name));
    }

    private static void AddItem(XElement array, string text, string? language = null, bool first = false)
    {
        var item = new XElement(Rdf + "li", language is null ? null : new XAttribute(Language, language), text);
        if (first && array.Elements().FirstOrDefault() is { } next)
        {
            var indent = next.PreviousNode is XText space && IsBlank(space) ? new XText(space.Value) : null;
            next.AddBeforeSelf(item, indent);
            return;
        }

        AppendIndented(array, item);
    }

    private static void Reset(XElement property)
    {
        property.RemoveNodes();
        property.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration).Remove();
    }

    // Puts the child on its own line if the parent is on its own line.
    private static XElement AppendIndented(XElement parent, XElement child)
    {
        if (parent.PreviousNode is not XText before || !IsBlank(before) || !before.Value.Contains('\n', StringComparison.Ordinal))
        {
            parent.Add(child);
            return child;
        }

        var indent = before.Value[before.Value.LastIndexOf('\n')..];
        if (parent.LastNode is XText last && IsBlank(last))
        {
            last.Remove();
        }

        parent.Add(new XText(indent + " "), child, new XText(indent));
        return child;
    }

    private static void RemoveWithIndent(XElement element)
    {
        if (element.PreviousNode is XText before && IsBlank(before))
        {
            before.Remove();
        }

        element.Remove();
    }

    private static bool IsBlank(XText text) => string.IsNullOrWhiteSpace(text.Value);

    // XML can't hold most control characters or half a surrogate pair, and reads every line break as \n.
    private static string Clean(string text)
    {
        var lines = text.ReplaceLineEndings("\n");
        var clean = new System.Text.StringBuilder(lines.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            if (XmlConvert.IsXmlChar(lines[i]))
            {
                clean.Append(lines[i]);
            }
            else if (i + 1 < lines.Length && XmlConvert.IsXmlSurrogatePair(lines[i + 1], lines[i]))
            {
                clean.Append(lines[i]).Append(lines[++i]);
            }
        }

        return clean.ToString();
    }
}
