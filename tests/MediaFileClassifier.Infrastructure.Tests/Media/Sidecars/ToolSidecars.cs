namespace MediaFileClassifier.Infrastructure.Tests.Media.Sidecars;

/// <summary>
/// Sidecars in the style of other tools, written by hand after their documented output.
/// </summary>
internal static class ToolSidecars
{
    /// <summary>
    /// darktable: an edit history, values as attributes, keywords as a Seq, and a comment.
    /// </summary>
    public const string Darktable =
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <!-- edited in darktable -->
        <x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="XMP Core 4.4.0-Exiv2">
         <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
          <rdf:Description rdf:about="" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:darktable="http://darktable.sf.net/" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:lr="http://ns.adobe.com/lightroom/1.0/" xmp:Rating="3" darktable:xmp_version="5" darktable:history_end="2">
           <darktable:history>
            <rdf:Seq>
             <rdf:li darktable:num="0" darktable:operation="exposure" darktable:params="gz03eJxjYGBg" />
             <rdf:li darktable:num="1" darktable:operation="flip" darktable:params="ffffffff" />
            </rdf:Seq>
           </darktable:history>
           <dc:subject>
            <rdf:Seq>
             <rdf:li>beach</rdf:li>
             <rdf:li>darktable|exported</rdf:li>
            </rdf:Seq>
           </dc:subject>
           <lr:hierarchicalSubject>
            <rdf:Seq>
             <rdf:li>places|beach</rdf:li>
            </rdf:Seq>
           </lr:hierarchicalSubject>
          </rdf:Description>
         </rdf:RDF>
        </x:xmpmeta>

        """;

    /// <summary>
    /// digiKam: packet markers, a title in two languages, and its own tag list.
    /// </summary>
    public const string DigiKam =
        """
        <?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?>
        <x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="XMP Core 6.0.0">
         <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
          <rdf:Description rdf:about="" xmlns:digiKam="http://www.digikam.org/ns/1.0/" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:exif="http://ns.adobe.com/exif/1.0/" digiKam:PickLabel="2">
           <digiKam:TagsList>
            <rdf:Seq>
             <rdf:li>Places/Rome</rdf:li>
            </rdf:Seq>
           </digiKam:TagsList>
           <exif:UserComment>
            <rdf:Alt>
             <rdf:li xml:lang="x-default">Tom &amp; Ana &lt;3</rdf:li>
            </rdf:Alt>
           </exif:UserComment>
           <dc:title>
            <rdf:Alt>
             <rdf:li xml:lang="x-default">Old title</rdf:li>
             <rdf:li xml:lang="de-DE">Alter Titel</rdf:li>
            </rdf:Alt>
           </dc:title>
           <dc:subject>
            <rdf:Bag>
             <rdf:li>Rome</rdf:li>
            </rdf:Bag>
           </dc:subject>
          </rdf:Description>
         </rdf:RDF>
        </x:xmpmeta>
        <?xpacket end="w"?>
        """;

    /// <summary>
    /// Lightroom: no XML declaration, several Description blocks, develop settings, and a prefix other than dc.
    /// </summary>
    public const string Lightroom =
        """
        <x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="Adobe XMP Core 7.0-c000">
         <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
          <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:Exposure2012="+0.35" crs:HasSettings="True">
           <crs:ToneCurvePV2012>
            <rdf:Seq>
             <rdf:li>0, 0</rdf:li>
             <rdf:li>255, 255</rdf:li>
            </rdf:Seq>
           </crs:ToneCurvePV2012>
          </rdf:Description>
          <rdf:Description rdf:about="" xmlns:core="http://purl.org/dc/elements/1.1/" core:format="image/x-canon-cr2">
           <core:creator>
            <rdf:Seq>
             <rdf:li>Someone</rdf:li>
            </rdf:Seq>
           </core:creator>
           <core:subject>
            <rdf:Bag>
             <rdf:li>holiday</rdf:li>
            </rdf:Bag>
           </core:subject>
          </rdf:Description>
         </rdf:RDF>
        </x:xmpmeta>
        """;
}
