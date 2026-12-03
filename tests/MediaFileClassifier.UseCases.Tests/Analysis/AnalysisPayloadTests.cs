using MediaFileClassifier.UseCases.Analysis.Pipeline;

namespace MediaFileClassifier.UseCases.Tests.Analysis;

/// <summary>
/// Tests for <see cref="AnalysisPayload"/>: the staged flag (E08-S06-T03) round-trips and old payloads still read.
/// </summary>
public sealed class AnalysisPayloadTests
{
    [Fact]
    public void Serialize_EveryAnalyzerApplied_IsNoPayload() => Assert.Null(AnalysisPayload.Serialize(null));

    [Theory]
    [InlineData(null, true)]
    [InlineData("ocr", true)]
    [InlineData("ocr", false)]
    public void Serialize_RoundTripsTheAnalyzersAndTheStagedFlag(string? analyzer, bool staged)
    {
        var payload = AnalysisPayload.Serialize(analyzer is null ? null : [analyzer], staged);

        Assert.Equal(analyzer is null ? null : [analyzer], AnalysisPayload.ReadAnalyzers(payload));
        Assert.Equal(staged, AnalysisPayload.ReadStaged(payload));
    }

    [Fact]
    public void Serialize_RoundTripsTheReturnToReviewFlag()
    {
        var payload = AnalysisPayload.Serialize(null, returnToReview: true);

        Assert.Null(AnalysisPayload.ReadAnalyzers(payload));
        Assert.False(AnalysisPayload.ReadStaged(payload));
        Assert.True(AnalysisPayload.ReadReturnToReview(payload));
        Assert.False(AnalysisPayload.ReadReturnToReview("""{"analyzers":["ocr"]}"""));
    }

    [Fact]
    public void Read_APayloadFromBeforeStaging_IsNotStaged()
    {
        const string Old = """{"analyzers":["ocr"]}""";

        Assert.Equal(["ocr"], AnalysisPayload.ReadAnalyzers(Old));
        Assert.False(AnalysisPayload.ReadStaged(Old));
        Assert.False(AnalysisPayload.ReadStaged(null));
    }
}
