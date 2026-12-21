using System.Text;
using System.Text.Json;
using MediaFileClassifier.UseCases.LibraryPackages.FlatExport;

namespace MediaFileClassifier.UseCases.Tests.LibraryPackages;

public sealed class FlatExportFileTests
{
    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("=SUM(A1)", "'=SUM(A1)")]
    [InlineData("+1", "'+1")]
    [InlineData("-x", "'-x")]
    [InlineData("@home", "'@home")]
    [InlineData("a=b", "a=b")]
    public void CsvText_TextThatStartsLikeAFormula_IsMarkedAsText(string text, string expected) =>
        Assert.Equal(expected, FlatExportFile.CsvText(text));

    [Fact]
    public void CsvText_List_JoinsWithTheSemicolonSeparator() =>
        Assert.Equal("dog; grass", FlatExportFile.CsvText((IReadOnlyList<string>)["dog", "grass"]));

    [Fact]
    public void CsvText_TextOverTheCellLimit_IsCut()
    {
        var text = FlatExportFile.CsvText(new string('x', 40000));

        Assert.Equal(FlatExportFile.MaxCsvCellLength, text.Length);
        Assert.EndsWith("…", text, StringComparison.Ordinal);
    }

    [Fact]
    public void CsvText_ValuesOfOtherTypes_UseTheInvariantCulture()
    {
        Assert.Equal(string.Empty, FlatExportFile.CsvText(null));
        Assert.Equal("yes", FlatExportFile.CsvText(true));
        Assert.Equal("1234", FlatExportFile.CsvText(1234L));
        Assert.Equal("1.5", FlatExportFile.CsvText(1.5));
        Assert.Equal("2026-12-20 10:30:00", FlatExportFile.CsvText(new DateTimeOffset(2026, 12, 20, 12, 30, 0, TimeSpan.FromHours(2))));
    }

    [Fact]
    public void Csv_CellsWithSeparatorsQuotesAndLineBreaks_AreQuoted()
    {
        using var stream = new MemoryStream();
        using (var writer = FlatExportFile.StartCsv(stream, ["a", "b"]))
        {
            FlatExportFile.WriteCsvRow(writer, ["say \"hi\", ok", "line1\nline2"]);
        }

        var bytes = stream.ToArray();
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Equal("a,b\r\n\"say \"\"hi\"\", ok\",\"line1\nline2\"\r\n", Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
    }

    [Fact]
    public void Json_Row_WritesTypedValues()
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            FlatExportFile.WriteJsonRow(
                json,
                ["name", "size", "ok", "when", "tags", "none"],
                ["é", 5L, true, new DateTimeOffset(2026, 12, 20, 12, 30, 0, TimeSpan.FromHours(2)), (IReadOnlyList<string>)["a", "b"], null]);
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        var row = document.RootElement;
        Assert.Equal("é", row.GetProperty("name").GetString());
        Assert.Equal(5, row.GetProperty("size").GetInt64());
        Assert.True(row.GetProperty("ok").GetBoolean());
        Assert.Equal("2026-12-20T10:30:00Z", row.GetProperty("when").GetString());
        Assert.Equal(["a", "b"], row.GetProperty("tags").EnumerateArray().Select(entry => entry.GetString()));
        Assert.Equal(JsonValueKind.Null, row.GetProperty("none").ValueKind);
    }
}
