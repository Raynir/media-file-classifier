using System.Xml.Linq;

namespace MediaFileClassifier.Infrastructure.Tests.Sidecars;

/// <summary>
/// Makes XMP sidecars with given values.
/// </summary>
internal static class TestSidecar
{
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Meta = "adobe:ns:meta/";

    public static string Create(IEnumerable<string> keywords, string? title = null, string? description = null) =>
        new XElement(
            Meta + "xmpmeta",
            new XElement(
                Rdf + "RDF",
                new XElement(
                    Rdf + "Description",
                    Text("title", title),
                    Text("description", description),
                    new XElement(Dc + "subject", new XElement(Rdf + "Bag", keywords.Select(keyword => new XElement(Rdf + "li", keyword))))))).ToString();

    private static XElement? Text(string name, string? value) => value is null
        ? null
        : new XElement(Dc + name, new XElement(Rdf + "Alt", new XElement(Rdf + "li", new XAttribute(XNamespace.Xml + "lang", "x-default"), value)));
}
