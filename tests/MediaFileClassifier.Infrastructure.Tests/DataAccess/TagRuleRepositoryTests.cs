using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.Infrastructure.Tests.DataAccess;

/// <summary>
/// Tests for the stored tag rules (E07-S05-T03) and for how storing an analysis run follows them.
/// </summary>
public sealed class TagRuleRepositoryTests : IAsyncLifetime
{
    private LibraryTestBed bed = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => bed = await LibraryTestBed.CreateAsync();

    public async ValueTask DisposeAsync() => await bed.DisposeAsync();

    [Fact]
    public async Task Update_StoresTheRules_AlsoAfterReopening()
    {
        var raised = 0;
        bed.Library.TagRules.Changed += (_, _) => raised++;
        Assert.Empty((await bed.Library.TagRules.GetAsync(Token)).Rules);

        await bed.Library.TagRules.UpdateAsync(rules => rules.Merge(Names("Щенок"), TagName.From("dog"), "пёс", bed.Clock.Tick()).Block(Names("blurry"), bed.Clock.Tick()), Token);
        await bed.ReopenAsync();

        var stored = await bed.Library.TagRules.GetAsync(Token);
        Assert.Equal(2, stored.Rules.Count);
        Assert.Equal(("dog", "пёс"), (stored.Find(TagName.From("щенок"))!.Target!.Value, stored.Find(TagName.From("щенок"))!.OtherForm));
        Assert.True(stored.Find(TagName.From("BLURRY"))!.IsBlock);
        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task Revert_AfterReopening_PutsTheRulesBack()
    {
        await bed.Library.TagRules.UpdateAsync(rules => rules.Merge(Names("puppy"), TagName.From("dog"), null, bed.Clock.Tick()), Token);
        var before = await bed.Library.TagRules.GetAsync(Token);

        // The clock has more than milliseconds; the stored time doesn't.
        var changes = await bed.Library.TagRules.UpdateAsync(rules => rules.Merge(Names("dog"), TagName.From("animal"), null, bed.Clock.Tick().AddTicks(1234)), Token);
        await bed.ReopenAsync();
        await bed.Library.TagRules.UpdateAsync(rules => rules.Revert(changes), Token);

        Assert.Empty(before.ChangesTo(await bed.Library.TagRules.GetAsync(Token)));
    }

    [Fact]
    public async Task Update_ThatChangesNothing_RaisesNothing()
    {
        bed.Library.TagRules.Changed += (_, _) => Assert.Fail("Nothing changed.");

        Assert.Empty(await bed.Library.TagRules.UpdateAsync(rules => rules.Remove(Names("dog")), Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StoringARun_AnalyzedBeforeTheRuleWasMade_FollowsIt(bool staged)
    {
        var item = bed.NewItem(1);
        await bed.Library.Items.AddAsync(item, Token);
        var (run, tags, state) = Analyze(item, "puppy", "dog", "blurry", "grass");
        await bed.Library.TagRules.UpdateAsync(
            rules => rules.Merge(Names("puppy"), TagName.From("dog"), null, bed.Clock.Tick()).Block(Names("blurry"), bed.Clock.Tick()), Token);

        await (staged
            ? bed.Library.AnalyzerStates.StageRunAsync(run, [], tags, state, Token)
            : bed.Library.AnalyzerStates.ApplyRunAsync(run, [], tags, 1, state, Token));

        var stored = await bed.Library.Metadata.GetAsync(item.Id, Token);
        Assert.Equal(["dog", "grass"], stored.GetRunTags(run.Id).Select(tag => tag.Tag.Value).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task UserTags_IgnoreTheRules()
    {
        var item = bed.NewItem(1);
        await bed.Library.Items.AddAsync(item, Token);
        await bed.Library.TagRules.UpdateAsync(rules => rules.Block(Names("blurry"), bed.Clock.Tick()), Token);

        await bed.Library.Metadata.UpdateAsync(item.Id, metadata => metadata.AddTag(TagName.From("blurry"), bed.Clock.Tick()), Token);

        Assert.Equal("blurry", Assert.Single((await bed.Library.Metadata.GetAsync(item.Id, Token)).GetEffectiveTags()).Tag.Value);
    }

    private static TagName[] Names(params string[] names) => [.. names.Select(TagName.From)];

    private (AnalysisRun Run, TagAssignment[] Tags, AnalyzerState State) Analyze(MediaItem item, params string[] tags)
    {
        var run = AnalysisRun.Start(item.Id, AnalyzerKeys.Describer, bed.Model, "p1", bed.Clock.Tick());
        run.Complete(bed.Clock.Tick());
        var now = bed.Clock.GetUtcNow();
        return (run, [.. tags.Select(tag => TagAssignment.Ai(run, TagName.From(tag), 0.5, now))], AnalyzerState.Done(item.Id, AnalyzerKeys.Describer, run.Id, now));
    }
}
