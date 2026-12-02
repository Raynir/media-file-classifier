using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.AI;
using MediaFileClassifier.Testing.AI;

namespace MediaFileClassifier.Infrastructure.Tests.AI;

/// <summary>
/// Tests for the confidence an OCR result reports and which providers declare it (E08-S05-T01).
/// </summary>
public sealed class OcrConfidenceTests
{
    [Fact]
    public void Confidence_IsTheLengthWeightedMeanOfTheRegions()
    {
        var result = new OcrResult("HELLO WORLD")
        {
            Regions = [new OcrRegion("HELLO", 1.0, []), new OcrRegion("OK", 0.5, [])],
        };

        // (5 * 1.0 + 2 * 0.5) / 7
        Assert.Equal(0.8571, result.Confidence);
    }

    [Fact]
    public void Confidence_IsNullWithoutRegions()
    {
        Assert.Null(new OcrResult("HELLO").Confidence);
        Assert.Null(new OcrResult(string.Empty).Confidence);
    }

    [Fact]
    public void ConfidenceFields_AreEmptyByDefault_AndDeclaredByAProviderThatReportsThem()
    {
        IAiProvider describer = new FakeImageDescriber();
        IAiProvider declaring = new FakeOcrProvider();

        Assert.Empty(describer.ConfidenceFields);
        Assert.Equal([DescriptiveField.OcrText], declaring.ConfidenceFields);
    }
}
