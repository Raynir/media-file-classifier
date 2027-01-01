using MediaFileClassifier.UseCases.Analysis.AnalyzeScope;
using MediaFileClassifier.UseCases.Analysis.Pipeline;

namespace MediaFileClassifier.UseCases.Tests.Analysis;

public sealed class OutdatedJobTests
{
    [Fact]
    public void AStagedReanalysisOfOutdatedItems_IsOneToo()
    {
        Assert.True(AnalyzeScopeCommandHandler.IsOutdatedJob("Re-index 5 outdated items"));
        Assert.True(AnalyzeScopeCommandHandler.IsOutdatedJob("Re-index 5 outdated items" + AnalysisStages.StagedSuffix));
        Assert.False(AnalyzeScopeCommandHandler.IsOutdatedJob("Re-index 5 items" + AnalysisStages.StagedSuffix));
    }
}
