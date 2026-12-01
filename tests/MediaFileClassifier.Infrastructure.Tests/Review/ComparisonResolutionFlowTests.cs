using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Tests.Metadata;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Review.CompareRuns;

namespace MediaFileClassifier.Infrastructure.Tests.Review;

/// <summary>
/// Tests for the per-field resolutions of the re-analysis comparison (E08-S06-T02) against a real library: each
/// resolution, applied through <see cref="EditMetadataCommand"/>, is reflected in the item's provenance after a reload.
/// </summary>
public sealed class ComparisonResolutionFlowTests : IAsyncLifetime
{
    private static readonly DescriptiveField Title = DescriptiveField.Title;

    private MetadataTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await MetadataTestBed.CreateAsync();

    public ValueTask DisposeAsync() => bed.DisposeAsync();

    [Fact]
    public async Task Query_ReturnsTheComparison_WithModelNames()
    {
        await bed.ApplyRunAsync("Beach", ["sea"]);
        var second = await bed.ApplyRunAsync("Beach day", ["dog"]);

        var view = await bed.Sender.Send(new GetRunComparisonQuery(bed.Item.Id), Token);

        Assert.NotNull(view);
        Assert.Equal(second.Id, view.Comparison.Runs[0].NewRun.Id);
        Assert.Equal(bed.Library.Model.ModelName, view.ModelName(second));
        Assert.True(Assert.Single(view.Comparison.Fields).IsChanged);
        Assert.Equal(2, view.Comparison.Tags.Count);
    }

    [Fact]
    public async Task Query_WithoutAnyRun_ReturnsNull()
    {
        Assert.Null(await bed.Sender.Send(new GetRunComparisonQuery(bed.Item.Id), Token));
    }

    [Fact]
    public async Task AcceptNew_OnAnUntouchedField_IsAcceptedFromTheNewRun()
    {
        await bed.ApplyRunAsync("Beach", []);
        var second = await bed.ApplyRunAsync("Beach day", []);

        await ResolveAsync([new FieldChoice(Title, FieldResolution.AcceptNew)], []);

        AssertAccepted(await EffectiveTitleAsync(), "Beach day", second);
    }

    [Fact]
    public async Task AcceptNew_OnAnEditedFieldWithASuggestion_ReplacesIt_AndClearsTheSuggestion()
    {
        await bed.ApplyRunAsync("Beach", []);
        await EditAsync(new MetadataEdit.SetField(Title, FieldValue.FromText("Sunny day")));
        var second = await bed.ApplyRunAsync("Beach day", []);

        await ResolveAsync([new FieldChoice(Title, FieldResolution.AcceptNew)], []);

        var title = await EffectiveTitleAsync();
        AssertAccepted(title, "Beach day", second);
        Assert.Null(title.SuggestionRunId);
    }

    [Fact]
    public async Task KeepCurrent_KeepsTheEditedValue_AndDismissesTheSuggestion()
    {
        await bed.ApplyRunAsync("Beach", []);
        await EditAsync(new MetadataEdit.SetField(Title, FieldValue.FromText("Sunny day")));
        await bed.ApplyRunAsync("Beach day", []);

        await ResolveAsync([new FieldChoice(Title, FieldResolution.KeepCurrent)], []);

        var title = await EffectiveTitleAsync();
        Assert.Equal(("Sunny day", UserValueOrigin.Edited, null), (title.Value.Text, title.Origin, title.SuggestionRunId));
        Assert.False((await bed.GetAsync()).HasNewAiSuggestions);
    }

    [Fact]
    public async Task RestorePrevious_OnAnUntouchedField_IsAcceptedFromThePreviousRun_AndSurvivesReanalysis()
    {
        var first = await bed.ApplyRunAsync("Beach", []);
        await bed.ApplyRunAsync("Beach day", []);

        await ResolveAsync([new FieldChoice(Title, FieldResolution.RestorePrevious)], []);

        AssertAccepted(await EffectiveTitleAsync(), "Beach", first);
        await bed.ApplyRunAsync("Beach at noon", []);
        Assert.Equal("Beach", (await EffectiveTitleAsync()).Value.Text);
    }

    [Fact]
    public async Task RestorePrevious_OnAnEditedField_ReplacesTheEditedValue()
    {
        var first = await bed.ApplyRunAsync("Beach", []);
        await EditAsync(new MetadataEdit.SetField(Title, FieldValue.FromText("Sunny day")));
        await bed.ApplyRunAsync("Beach day", []);

        await ResolveAsync([new FieldChoice(Title, FieldResolution.RestorePrevious)], []);

        var title = await EffectiveTitleAsync();
        AssertAccepted(title, "Beach", first);
        Assert.Null(title.SuggestionRunId);
    }

    [Fact]
    public async Task UndecidedRows_KeepTheirSuggestions()
    {
        await bed.ApplyRunAsync("Beach", ["sea"], description: "Two people");
        await EditAsync(new MetadataEdit.SetField(Title, FieldValue.FromText("Sunny day")));
        await bed.ApplyRunAsync("Beach day", ["sea"], description: "Two people and a dog");

        await ResolveAsync([new FieldChoice(DescriptiveField.Description, FieldResolution.AcceptNew)], []);

        Assert.NotNull((await bed.GetAsync()).GetUserValue(Title)?.SuggestionRunId);
    }

    [Fact]
    public async Task AddedTag_Accept_IsAcceptedFromTheNewRun()
    {
        await bed.ApplyRunAsync("Beach", ["beach"]);
        var second = await bed.ApplyRunAsync("Beach", ["beach", "dog"]);

        await ResolveAsync([], [new TagChoice(TagName.From("dog"), true)]);

        var dog = await EffectiveTagAsync("dog");
        Assert.Equal((MetadataSource.User, UserValueOrigin.Accepted, second.Id), (dog?.Source, dog?.Origin, dog?.RunId));
        Assert.Empty((await bed.GetAsync()).TagSuggestions);
    }

    [Fact]
    public async Task AddedTag_Dismiss_RejectsIt_WithATombstoneFromTheNewRun()
    {
        await bed.ApplyRunAsync("Beach", ["beach"]);
        var second = await bed.ApplyRunAsync("Beach", ["beach", "dog"]);

        await ResolveAsync([], [new TagChoice(TagName.From("dog"), false)]);

        var metadata = await bed.GetAsync();
        Assert.Null(await EffectiveTagAsync("dog"));
        Assert.Equal(second.Id, Assert.Single(metadata.Rejections).RejectedFrom?.RunId);
        Assert.Empty(metadata.TagSuggestions);
    }

    [Fact]
    public async Task RemovedTag_Dismiss_KeepsItAsAcceptedFromThePreviousRun()
    {
        var first = await bed.ApplyRunAsync("Beach", ["beach", "sea"]);
        await bed.ApplyRunAsync("Beach", ["beach"]);

        await ResolveAsync([], [new TagChoice(TagName.From("sea"), false)]);

        var sea = await EffectiveTagAsync("sea");
        Assert.Equal((MetadataSource.User, UserValueOrigin.Accepted, first.Id), (sea?.Source, sea?.Origin, sea?.RunId));
    }

    [Fact]
    public async Task RemovedTag_AcceptOnAnUntouchedTag_WritesNothing()
    {
        await bed.ApplyRunAsync("Beach", ["beach", "sea"]);
        await bed.ApplyRunAsync("Beach", ["beach"]);

        var result = await ResolveAsync([], [new TagChoice(TagName.From("sea"), true)]);

        Assert.Empty(result.ChangedItemIds);
        Assert.Null(await EffectiveTagAsync("sea"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovedTag_TheUserAccepted_FollowsOrDismissesTheSuggestion(bool accept)
    {
        await bed.ApplyRunAsync("Beach", ["sea"]);
        await EditAsync(new MetadataEdit.ConfirmTag(TagName.From("sea")));
        await bed.ApplyRunAsync("Beach", []);

        await ResolveAsync([], [new TagChoice(TagName.From("sea"), accept)]);

        var metadata = await bed.GetAsync();
        Assert.Equal(!accept, metadata.GetEffectiveTags().Any(tag => tag.Tag.Value == "sea"));
        Assert.Empty(metadata.TagSuggestions);
    }

    [Fact]
    public async Task Resolution_OfAPrunedRun_ChangesNothing()
    {
        var first = await bed.ApplyRunAsync("Beach", []);
        await bed.ApplyRunAsync("Beach day", []);
        var stale = (await bed.GetAsync()).CompareRuns()!;
        await bed.ApplyRunAsync("Beach at noon", []);

        var result = await bed.Sender.Send(
            new EditMetadataCommand([bed.Item.Id], ComparisonChoices.ToEdits(stale, [new FieldChoice(Title, FieldResolution.RestorePrevious)], [])),
            Token);

        Assert.Empty(result.ChangedItemIds);
        Assert.DoesNotContain((await bed.GetAsync()).Runs, run => run.Id == first.Id);
    }

    [Fact]
    public void ToEdits_ResolutionTheRowDoesNotOffer_Throws()
    {
        var metadata = new ItemMetadata(bed.Item.Id);
        var run = AnalysisRun.Start(bed.Item.Id, "describe", bed.Library.Model, null, DateTimeOffset.UnixEpoch);
        run.Complete(DateTimeOffset.UnixEpoch);
        metadata.ApplyRun(run, [AiFieldValue.For(run, Title, FieldValue.FromText("Beach"), null, DateTimeOffset.UnixEpoch)], [], 1);

        Assert.Throws<ArgumentException>(() =>
            ComparisonChoices.ToEdits(metadata.CompareRuns()!, [new FieldChoice(Title, FieldResolution.KeepCurrent)], []));
    }

    private static void AssertAccepted(ResolvedField field, string text, AnalysisRun run) =>
        Assert.Equal(
            (text, MetadataSource.User, (UserValueOrigin?)UserValueOrigin.Accepted, (Domain.Identity.Id<AnalysisRun>?)run.Id),
            (field.Value.Text, field.Source, field.Origin, field.RunId));

    private async Task<EditMetadataResult> ResolveAsync(FieldChoice[] fields, TagChoice[] tags)
    {
        var comparison = (await bed.Sender.Send(new GetRunComparisonQuery(bed.Item.Id), Token))!.Comparison;
        return await bed.Sender.Send(new EditMetadataCommand([bed.Item.Id], ComparisonChoices.ToEdits(comparison, fields, tags)), Token);
    }

    private Task<EditMetadataResult> EditAsync(MetadataEdit edit) =>
        bed.Sender.Send(new EditMetadataCommand([bed.Item.Id], [edit]), Token);

    private async Task<ResolvedField> EffectiveTitleAsync() => (await bed.GetAsync()).GetEffectiveValue(Title)!;

    private async Task<ResolvedTag?> EffectiveTagAsync(string tag) =>
        (await bed.GetAsync()).GetEffectiveTags().FirstOrDefault(resolved => resolved.Tag.Value == tag);
}
