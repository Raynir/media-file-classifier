using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.Domain.Tests.Metadata;

/// <summary>
/// Applies analysis runs with any fields and tags, for the re-analysis comparison tests (E08-S06).
/// </summary>
internal sealed class ComparisonFixture
{
    private readonly ModelRegistration model = ModelRegistration.Create("onnx", "llava", "1.6", null, null, ItemMetadataFixture.Start);

    public ComparisonFixture() => Metadata = new ItemMetadata(ItemId);

    public Id<MediaItem> ItemId { get; } = Id<MediaItem>.New();

    public ItemMetadata Metadata { get; }

    public DateTimeOffset Now { get; private set; } = ItemMetadataFixture.Start;

    public AnalysisRun Run(
        IEnumerable<(DescriptiveField Field, FieldValue Value)> values,
        string[]? tags = null,
        int retained = 1,
        string analyzer = AnalyzerKeys.Describer)
    {
        var now = Tick();
        var run = AnalysisRun.Start(ItemId, analyzer, model, "v1", now);
        run.Complete(now);
        Metadata.ApplyRun(
            run,
            values.Select(value => AiFieldValue.For(run, value.Field, value.Value, null, now)),
            (tags ?? []).Select(tag => TagAssignment.Ai(run, TagName.From(tag), 0.8, now)),
            retained);
        return run;
    }

    public AnalysisRun Stage(
        IEnumerable<(DescriptiveField Field, FieldValue Value)> values,
        string[]? tags = null,
        string analyzer = AnalyzerKeys.Describer)
    {
        var now = Tick();
        var run = AnalysisRun.Start(ItemId, analyzer, model, "v1", now);
        run.Complete(now);
        Metadata.StageRun(
            run,
            values.Select(value => AiFieldValue.For(run, value.Field, value.Value, null, now)),
            (tags ?? []).Select(tag => TagAssignment.Ai(run, TagName.From(tag), 0.8, now)));
        return run;
    }

    public DateTimeOffset Tick()
    {
        Now = Now.AddMinutes(1);
        return Now;
    }
}
