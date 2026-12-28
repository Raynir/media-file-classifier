using System.Collections;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Text;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Testing.Files;
using Microsoft.Data.Sqlite;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

/// <summary>
/// One test per merge scenario of the final merge rules (E07-S09-T03, <c>docs/library-package-format.md</c>): a source
/// library is written to a package by the real writer and merged into a target library pair by pair.
/// </summary>
public sealed class LibraryPackageMergerTests : IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = LibraryTestBed.Start;
    private readonly TemporaryFolder output = new();
    private LibraryTestBed source = null!;
    private LibraryTestBed target = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string PackagePath => output.Combine("merge" + LibraryPackageFormat.Extension);

    public async ValueTask InitializeAsync()
    {
        source = await LibraryTestBed.CreateAsync();
        target = await LibraryTestBed.CreateAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await source.DisposeAsync();
        await target.DisposeAsync();
        output.Dispose();
    }

    [Fact]
    public async Task UserValue_TargetHasNone_IsAddedWithItsTime()
    {
        var (from, to) = await PairAsync();
        await EditAsync(source, from, DescriptiveField.Description, "Beach day", T0.AddDays(1));

        var result = await MergeAsync((from, to));

        var value = (await target.Library.Metadata.GetAsync(to.Id, Token)).GetUserValue(DescriptiveField.Description)!;
        Assert.Equal("Beach day", value.Value.Text);
        Assert.Equal(T0.AddDays(1), value.UpdatedAt);
        Assert.Equal([to.Id], result.ChangedItemIds);
        Assert.Empty(result.Conflicts);
    }

    [Fact]
    public async Task Merge_LogsWhatTheSidecarsNeed_AlsoForAnItemThatShowedNothing()
    {
        var (from, to) = await PairAsync();
        await TagAsync(source, from, "beach", T0.AddDays(1));
        var start = await target.Library.SidecarChanges.GetLatestPositionAsync(Token);

        await MergeAsync((from, to));

        var changes = await target.Library.SidecarChanges.ReadChangesAsync(to.FolderId, start, 100, Token);
        Assert.Equal([to.Id], changes.Items.Keys);
        Assert.False(changes.HasGap);
    }

    [Fact]
    public async Task UserValue_EqualOnBothSides_ChangesNothing()
    {
        var (from, to) = await PairAsync();
        await EditAsync(source, from, DescriptiveField.Title, "Sunset", T0.AddDays(2));
        await EditAsync(target, to, DescriptiveField.Title, "Sunset", T0.AddDays(1));

        var result = await MergeAsync((from, to));

        Assert.Empty(result.ChangedItemIds);
        Assert.Empty(result.Conflicts);
        Assert.Equal(T0.AddDays(1), (await target.Library.Metadata.GetAsync(to.Id, Token)).GetUserValue(DescriptiveField.Title)!.UpdatedAt);
    }

    [Fact]
    public async Task UserValue_DiffersOnBothSides_IsAConflictAndKeepsTheLibrarysValue()
    {
        var (from, to) = await PairAsync();
        await EditAsync(source, from, DescriptiveField.Description, "Sunset at the beach", T0.AddDays(5));
        await EditAsync(target, to, DescriptiveField.Description, "Beach day", T0.AddDays(1));

        var result = await MergeAsync((from, to));

        Assert.Equal("Beach day", (await target.Library.Metadata.GetAsync(to.Id, Token)).GetUserValue(DescriptiveField.Description)!.Value.Text);
        var conflict = Assert.Single(result.Conflicts);
        Assert.Equal(PackageConflictKind.UserValue, conflict.Kind);
        Assert.Equal(DescriptiveField.Description, conflict.Field);
        Assert.Equal("Sunset at the beach", conflict.Incoming!.Text);
        Assert.Equal(T0.AddDays(5), conflict.IncomingChangedAt);
        Assert.Equal(from.Id.Value, conflict.PackageItemId);
    }

    [Fact]
    public async Task UserTags_OnBothSides_AreCombined()
    {
        var (from, to) = await PairAsync();
        await TagAsync(source, from, "beach", T0.AddDays(1));
        await TagAsync(source, from, "family", T0.AddDays(1));
        await TagAsync(target, to, "beach", T0.AddDays(2));
        await TagAsync(target, to, "summer", T0.AddDays(2));

        await MergeAsync((from, to));

        Assert.Equal(["beach", "family", "summer"], await UserTagsAsync(to));
    }

    [Fact]
    public async Task IncomingTag_NewerThanTheLibrarysTombstone_Wins()
    {
        var (from, to) = await PairAsync();
        await TagAsync(source, from, "dog", T0.AddDays(3));
        await RejectAsync(target, to, "dog", T0.AddDays(1));

        await MergeAsync((from, to));

        var metadata = await target.Library.Metadata.GetAsync(to.Id, Token);
        Assert.Contains("dog", await UserTagsAsync(to));
        Assert.Empty(metadata.Rejections);
    }

    [Fact]
    public async Task IncomingTag_OlderThanTheLibrarysTombstone_IsIgnored()
    {
        var (from, to) = await PairAsync();
        await TagAsync(source, from, "dog", T0.AddDays(1));
        await RejectAsync(target, to, "dog", T0.AddDays(3));

        var result = await MergeAsync((from, to));

        Assert.Empty(await UserTagsAsync(to));
        Assert.Single((await target.Library.Metadata.GetAsync(to.Id, Token)).Rejections);
        Assert.Empty(result.ChangedItemIds);
    }

    [Fact]
    public async Task IncomingTombstone_NewerThanTheLibrarysTag_RemovesIt()
    {
        var (from, to) = await PairAsync();
        await RejectAsync(source, from, "dog", T0.AddDays(3));
        await TagAsync(target, to, "dog", T0.AddDays(1));

        await MergeAsync((from, to));

        Assert.Empty(await UserTagsAsync(to));
        Assert.Equal("dog", Assert.Single((await target.Library.Metadata.GetAsync(to.Id, Token)).Rejections).Tag.Value);
    }

    [Fact]
    public async Task TagAndTombstone_AtTheSameTime_AreAConflict()
    {
        var (from, to) = await PairAsync();
        await RejectAsync(source, from, "dog", T0.AddDays(2));
        await TagAsync(target, to, "dog", T0.AddDays(2));

        var result = await MergeAsync((from, to));

        Assert.Equal(["dog"], await UserTagsAsync(to));
        var conflict = Assert.Single(result.Conflicts);
        Assert.Equal(PackageConflictKind.Tag, conflict.Kind);
        Assert.Equal("dog", conflict.Tag!.Value);
        Assert.False(conflict.IncomingFlag);
    }

    [Fact]
    public async Task TakeIncoming_OfATagConflict_KeepsTheOtherFormThePackageHad()
    {
        var (from, to) = await PairAsync();
        await source.Library.Metadata.UpdateAsync(
            from.Id, metadata => metadata.AddTag(TagName.From("zzyzx"), T0.AddDays(2), "зызыкс"), Token);
        await RejectAsync(target, to, "zzyzx", T0.AddDays(2));
        var conflict = Assert.Single((await MergeAsync((from, to))).Conflicts);
        Assert.Equal(("зызыкс", false), (conflict.IncomingOtherForm, conflict.IncomingIsOtherFormDerived));

        await target.Library.PackageMerger.TakeIncomingAsync([conflict], Token);

        var taken = Assert.Single((await target.Library.Metadata.GetAsync(to.Id, Token)).Tags, tag => tag.Source == MetadataSource.User);
        Assert.Equal(("зызыкс", false), (taken.OtherForm, taken.IsOtherFormDerived));
    }

    [Fact]
    public async Task TakeIncoming_OfATagConflictWithoutAForm_DerivesItFromTheDictionary()
    {
        var (from, to) = await PairAsync();
        await RejectAsync(target, to, "dog", T0.AddDays(2));
        var conflict = new PackageMergeConflict(
            to.Id, Guid.NewGuid(), PackageConflictKind.Tag, Tag: TagName.From("dog"), IncomingFlag: true, IncomingChangedAt: T0.AddDays(2));

        await target.Library.PackageMerger.TakeIncomingAsync([conflict], Token);

        var taken = Assert.Single((await target.Library.Metadata.GetAsync(to.Id, Token)).Tags, tag => tag.Source == MetadataSource.User);
        Assert.Equal((TagDictionary.Default.Translate("dog"), true), (taken.OtherForm, taken.IsOtherFormDerived));
        Assert.NotNull(taken.OtherForm);
    }

    [Fact]
    public async Task IncomingTombstone_TargetHasOnlyAnAiTag_IsAddedAndHidesIt()
    {
        var (from, to) = await PairAsync();
        await ApplyRunAsync(target, to, T0.AddDays(1), "Cat", ["cat"]);
        await RejectAsync(source, from, "cat", T0.AddDays(2));

        await MergeAsync((from, to));

        var metadata = await target.Library.Metadata.GetAsync(to.Id, Token);
        Assert.Single(metadata.Rejections);
        Assert.DoesNotContain(metadata.GetEffectiveTags(), tag => tag.Tag.Value == "cat");
    }

    [Fact]
    public async Task AiRun_TargetHasNone_IsAppliedAndActiveWithItsValuesAndTags()
    {
        var (from, to) = await PairAsync();
        var run = await ApplyRunAsync(source, from, T0.AddDays(1), "A cat on a sofa", ["cat"]);

        var result = await MergeAsync((from, to));

        var metadata = await target.Library.Metadata.GetAsync(to.Id, Token);
        var active = metadata.GetActiveRun("caption")!;
        Assert.Equal(run.Id, active.Id);
        Assert.Equal(target.Model.Id, active.ModelId);
        Assert.Equal("A cat on a sofa", metadata.GetEffectiveValue(DescriptiveField.Description)!.Value.Text);
        Assert.Contains(metadata.GetEffectiveTags(), tag => tag.Tag.Value == "cat");
        Assert.Empty(result.ReturnedToReview);
    }

    [Fact]
    public async Task AiRun_CompletedLater_IsAppliedAndSendsAReviewedItemBackToUnreviewed()
    {
        var (from, to) = await PairAsync(targetChange: item => item.MarkReviewed(ReviewOutcome.Accepted, T0.AddDays(1)));
        await ApplyRunAsync(target, to, T0.AddDays(1), "Old caption", []);
        var newer = await ApplyRunAsync(source, from, T0.AddDays(4), "New caption", []);

        var result = await MergeAsync((from, to));

        var metadata = await target.Library.Metadata.GetAsync(to.Id, Token);
        Assert.Equal(newer.Id, metadata.GetActiveRun("caption")!.Id);
        Assert.Single(metadata.GetPreviousRuns("caption"));
        Assert.Equal("New caption", metadata.GetEffectiveValue(DescriptiveField.Description)!.Value.Text);
        Assert.Equal([to.Id], result.ReturnedToReview);
        Assert.Equal(ReviewStatus.Unreviewed, (await target.Library.Items.GetAsync(to.Id, Token))!.ReviewStatus);
    }

    [Fact]
    public async Task AiRun_CompletedEarlier_IsIgnored()
    {
        var (from, to) = await PairAsync();
        var own = await ApplyRunAsync(target, to, T0.AddDays(4), "Mine", []);
        await ApplyRunAsync(source, from, T0.AddDays(1), "Older", []);

        var result = await MergeAsync((from, to));

        Assert.Equal(own.Id, (await target.Library.Metadata.GetAsync(to.Id, Token)).GetActiveRun("caption")!.Id);
        Assert.Empty(result.ChangedItemIds);
    }

    [Fact]
    public async Task SameAiRun_RejectedInThePackage_KeepsTheRejection()
    {
        var (from, to) = await PairAsync();
        await source.Library.Models.AddAsync(target.Model, Token);
        var run = await ApplyRunAsync(target, to, T0.AddDays(1), "Same", []);
        await ApplyRunAsync(source, from, T0.AddDays(1), "Same", [], model: target.Model, id: run.Id);
        await source.Library.Metadata.UpdateAsync(from.Id, metadata => metadata.RejectActiveRun("caption", T0.AddDays(2)), Token);

        await MergeAsync((from, to));

        var runs = (await target.Library.Metadata.GetAsync(to.Id, Token)).Runs;
        Assert.Equal(T0.AddDays(2), Assert.Single(runs).RejectedAt);
    }

    [Fact]
    public async Task TechnicalValues_AreAddedOnlyWhenTheLibraryHasNone()
    {
        var (from, to) = await PairAsync();
        var (from2, to2) = await PairAsync(2);
        await TechnicalAsync(source, from, "From the package");
        await TechnicalAsync(source, from2, "From the package");
        await TechnicalAsync(target, to2, "Read here");

        await MergeAsync((from, to), (from2, to2));

        Assert.Equal("From the package", (await target.Library.Metadata.GetAsync(to.Id, Token)).GetTechnicalValue(DescriptiveField.Title)!.Value.Text);
        Assert.Equal("Read here", (await target.Library.Metadata.GetAsync(to2.Id, Token)).GetTechnicalValue(DescriptiveField.Title)!.Value.Text);
    }

    [Theory]
    [InlineData(3, 1, true, false)] // incoming newer: taken
    [InlineData(1, 3, false, false)] // library newer: kept
    [InlineData(2, 2, false, true)] // same time: conflict
    [InlineData(null, null, false, true)] // never changed on either side: conflict
    [InlineData(1, null, true, false)] // no time is older than any time
    [InlineData(null, 1, false, false)]
    public async Task Favorite_NewerChangeWins(int? incomingDay, int? targetDay, bool expectFavorite, bool expectConflict)
    {
        var (from, to) = await PairAsync(
            sourceChange: item => Favorite(item, true, incomingDay),
            targetChange: item => Favorite(item, false, targetDay));

        var result = await MergeAsync((from, to));

        Assert.Equal(expectFavorite, (await target.Library.Items.GetAsync(to.Id, Token))!.IsFavorite);
        Assert.Equal(expectConflict, result.Conflicts.Any(conflict => conflict.Kind == PackageConflictKind.Favorite));
    }

    [Theory]
    [InlineData(3, 1, ReviewStatus.Reviewed, false)]
    [InlineData(1, 3, ReviewStatus.Unreviewed, false)]
    [InlineData(2, 2, ReviewStatus.Unreviewed, true)]
    public async Task ReviewStatus_NewerChangeWins(int incomingDay, int targetDay, ReviewStatus expected, bool expectConflict)
    {
        var (from, to) = await PairAsync(
            sourceChange: item => item.MarkReviewed(ReviewOutcome.Edited, T0.AddDays(incomingDay)),
            targetChange: item =>
            {
                item.MarkReviewed(ReviewOutcome.Accepted, T0);
                item.MarkUnreviewed(T0.AddDays(targetDay));
            });

        var result = await MergeAsync((from, to));

        var merged = (await target.Library.Items.GetAsync(to.Id, Token))!;
        Assert.Equal(expected, merged.ReviewStatus);
        Assert.Equal(expected == ReviewStatus.Reviewed ? ReviewOutcome.Edited : null, merged.ReviewOutcome);
        Assert.Equal(expectConflict, result.Conflicts.Any(conflict => conflict.Kind == PackageConflictKind.ReviewStatus));
    }

    [Fact]
    public async Task OnePackageItem_MatchedTwice_MergesIntoEachWithItsOwnRun()
    {
        var (from, to) = await PairAsync();
        var copy = target.NewItem(9);
        await target.Library.Items.AddAsync(copy, Token);
        await EditAsync(source, from, DescriptiveField.Title, "Twice", T0.AddDays(1));
        await ApplyRunAsync(source, from, T0.AddDays(1), "Caption", []);

        var result = await MergeAsync((from, to), (from, copy));

        var first = await target.Library.Metadata.GetAsync(to.Id, Token);
        var second = await target.Library.Metadata.GetAsync(copy.Id, Token);
        Assert.Equal("Twice", second.GetUserValue(DescriptiveField.Title)!.Value.Text);
        Assert.NotEqual(first.GetActiveRun("caption")!.Id, second.GetActiveRun("caption")!.Id);
        Assert.Equal(2, result.ChangedItemIds.Count);
    }

    [Fact]
    public async Task TwoPackageItems_ForOneLibraryItem_MergeInTurnAndTheSecondConflicts()
    {
        var (from, to) = await PairAsync();
        var other = source.NewItem(2);
        await source.Library.Items.AddAsync(other, Token);
        await EditAsync(source, from, DescriptiveField.Title, "First", T0.AddDays(1));
        await EditAsync(source, other, DescriptiveField.Title, "Second", T0.AddDays(2));

        var result = await MergeAsync((from, to), (other, to));

        Assert.Equal("First", (await target.Library.Metadata.GetAsync(to.Id, Token)).GetUserValue(DescriptiveField.Title)!.Value.Text);
        Assert.Equal(other.Id.Value, Assert.Single(result.Conflicts).PackageItemId);
    }

    [Fact]
    public async Task AcceptedValueAndTag_ReferToTheLibrarysModel()
    {
        var (from, to) = await PairAsync();
        await ApplyRunAsync(source, from, T0.AddDays(1), "Caption", ["beach"]);
        await source.Library.Metadata.UpdateAsync(
            from.Id,
            metadata =>
            {
                metadata.AcceptAiValue(DescriptiveField.Description, T0.AddDays(2));
                metadata.AcceptTag(TagName.From("beach"), T0.AddDays(2));
            },
            Token);

        await MergeAsync((from, to));

        var metadata = await target.Library.Metadata.GetAsync(to.Id, Token);
        Assert.NotEqual(source.Model.Id, target.Model.Id);
        Assert.Equal(target.Model.Id, metadata.GetUserValue(DescriptiveField.Description)!.AcceptedFrom!.ModelId);
        Assert.Equal(target.Model.Id, metadata.Tags.Single(tag => tag.Source == MetadataSource.User).AcceptedFrom!.ModelId);
    }

    [Fact]
    public async Task Models_AreMatchedByNameOrAddedWhenUnknown()
    {
        var (from, to) = await PairAsync();
        var unknown = ModelRegistration.Create("local", "florence", "2", "ABC", null, T0);
        await source.Library.Models.AddAsync(unknown, Token);
        await ApplyRunAsync(source, from, T0.AddDays(1), "Caption", [], model: unknown, analyzer: "ocr", field: DescriptiveField.OcrText);
        await ApplyRunAsync(source, from, T0.AddDays(1), "Caption", []);

        await MergeAsync((from, to));

        var metadata = await target.Library.Metadata.GetAsync(to.Id, Token);
        Assert.Equal(target.Model.Id, metadata.GetActiveRun("caption")!.ModelId);
        Assert.Equal(unknown.Id, metadata.GetActiveRun("ocr")!.ModelId);
        Assert.Contains(await target.Library.Models.GetAllAsync(Token), model => model.FileHash == "ABC");
    }

    [Fact]
    public async Task RepeatMerge_ChangesNothingTheSecondTime()
    {
        var (from, to) = await PairAsync(sourceChange: item => Favorite(item, true, 1));
        await EditAsync(source, from, DescriptiveField.Description, "Once", T0.AddDays(1));
        await TagAsync(source, from, "beach", T0.AddDays(1));
        await RejectAsync(source, from, "dog", T0.AddDays(1));
        await ApplyRunAsync(source, from, T0.AddDays(1), "Caption", ["cat"]);
        await MergeAsync((from, to));

        var again = await MergeAsync((from, to));

        Assert.Empty(again.ChangedItemIds);
        Assert.Empty(again.Conflicts);
    }

    [Fact]
    public async Task Failure_RollsBackEverythingMergedBefore()
    {
        var (from, to) = await PairAsync();
        await EditAsync(source, from, DescriptiveField.Title, "Merged", T0.AddDays(1));
        await WriteAsync();

        var pairs = new AfterFirst([new(from.Id.Value, to.Id), new(from.Id.Value, to.Id)], () => throw new InvalidOperationException("Failed on purpose."));

        await Assert.ThrowsAsync<InvalidOperationException>(() => target.Library.PackageMerger.MergeAsync(PackagePath, pairs, cancellationToken: Token));

        Assert.Null((await target.Library.Metadata.GetAsync(to.Id, Token)).GetUserValue(DescriptiveField.Title));
    }

    [Fact]
    public async Task LibraryItemGoneOrRemovedSinceTheMatching_IsSkippedAndTheRestMerges()
    {
        var (from, to) = await PairAsync();
        var (from2, to2) = await PairAsync(2, targetChange: item => item.ChangeStatus(MediaItemStatus.Excluded, T0));
        await EditAsync(source, from, DescriptiveField.Title, "Merged", T0.AddDays(1));
        await EditAsync(source, from2, DescriptiveField.Title, "Removed", T0.AddDays(1));
        await WriteAsync();

        var result = await target.Library.PackageMerger.MergeAsync(
            PackagePath,
            [new(from.Id.Value, Id<MediaItem>.New()), new(from2.Id.Value, to2.Id), new(from.Id.Value, to.Id)],
            cancellationToken: Token);

        Assert.Equal(1, result.MergedCount);
        Assert.Equal([to.Id], result.ChangedItemIds);
    }

    [Fact]
    public async Task UserValue_EqualExceptForItsOtherLanguage_GetsTheFormItMisses_AndIsNoConflict()
    {
        var (from, to) = await PairAsync();
        await source.Library.Metadata.UpdateAsync(from.Id, metadata => metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("Dog").WithOtherForm("Собака"), T0), Token);
        await EditAsync(target, to, DescriptiveField.Title, "Dog", T0.AddDays(1));
        var (from2, to2) = await PairAsync(2);
        await source.Library.Metadata.UpdateAsync(from2.Id, metadata => metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("Dog").WithOtherForm("Собака"), T0), Token);
        await target.Library.Metadata.UpdateAsync(to2.Id, metadata => metadata.EditValue(DescriptiveField.Title, FieldValue.FromText("Dog").WithOtherForm("Пёс"), T0), Token);

        var result = await MergeAsync((from, to), (from2, to2));

        Assert.Empty(result.Conflicts);
        Assert.Empty(result.Changes);
        var filled = (await target.Library.Metadata.GetAsync(to.Id, Token)).GetUserValue(DescriptiveField.Title)!;
        Assert.Equal(("Собака", T0.AddDays(1)), (filled.Value.OtherForm, filled.UpdatedAt));
        Assert.Equal("Пёс", (await target.Library.Metadata.GetAsync(to2.Id, Token)).GetUserValue(DescriptiveField.Title)!.Value.OtherForm);
    }

    [Fact]
    public async Task ReviewConflict_OfAnItemSentBackToUnreviewed_IsDropped()
    {
        var (from, to) = await PairAsync(
            sourceChange: item =>
            {
                item.MarkReviewed(ReviewOutcome.Accepted, T0);
                item.MarkUnreviewed(T0.AddDays(1));
            },
            targetChange: item => item.MarkReviewed(ReviewOutcome.Accepted, T0.AddDays(1)));
        await TagAsync(source, from, "beach", T0.AddDays(1));

        var result = await MergeAsync((from, to));

        Assert.Equal([to.Id], result.ReturnedToReview);
        Assert.Empty(result.Conflicts);
    }

    [Fact]
    public async Task Changes_SayWhatChangedPerItem()
    {
        var (from, to) = await PairAsync(sourceChange: item => Favorite(item, true, 1));
        await EditAsync(source, from, DescriptiveField.Title, "Dog", T0.AddDays(1));
        await TagAsync(source, from, "beach", T0.AddDays(1));
        await TagAsync(source, from, "family", T0.AddDays(1));

        var change = Assert.Single((await MergeAsync((from, to))).Changes);

        Assert.Equal(PackageItemChangeKinds.UserValues | PackageItemChangeKinds.Tags | PackageItemChangeKinds.Favorite, change.Kinds);
        Assert.Equal([DescriptiveField.Title], change.Fields);
        Assert.Equal(2, change.TagsAdded);
    }

    [Fact]
    public async Task TakeIncoming_WritesTheChosenValuesAsTheUsersChange()
    {
        var (from, to) = await PairAsync(
            sourceChange: item =>
            {
                Favorite(item, true, null);
                item.MarkReviewed(ReviewOutcome.Edited, T0.AddDays(1));
            },
            targetChange: item => item.MarkReviewed(ReviewOutcome.Accepted, T0.AddDays(1)));
        await EditAsync(source, from, DescriptiveField.Title, "Theirs", T0.AddDays(1));
        await EditAsync(target, to, DescriptiveField.Title, "Mine", T0.AddDays(1));
        await RejectAsync(source, from, "dog", T0.AddDays(2));
        await TagAsync(target, to, "dog", T0.AddDays(2));
        var conflicts = (await MergeAsync((from, to))).Conflicts;
        Assert.Equal(4, conflicts.Count);
        target.Clock.Advance(TimeSpan.FromDays(10));

        var changed = await target.Library.PackageMerger.TakeIncomingAsync(conflicts, Token);

        Assert.Equal([to.Id], changed);
        var metadata = await target.Library.Metadata.GetAsync(to.Id, Token);
        Assert.Equal("Theirs", metadata.GetUserValue(DescriptiveField.Title)!.Value.Text);
        Assert.Equal(target.Clock.GetUtcNow(), metadata.GetUserValue(DescriptiveField.Title)!.UpdatedAt);
        Assert.Empty(await UserTagsAsync(to));
        var item = (await target.Library.Items.GetAsync(to.Id, Token))!;
        Assert.True(item.IsFavorite);
        Assert.Equal(ReviewOutcome.Edited, item.ReviewOutcome);
        Assert.Empty((await MergeAsync((from, to))).Conflicts);
    }

    [Fact]
    public async Task TakeIncoming_OfARemovedItem_ChangesNothing()
    {
        var conflict = new PackageMergeConflict(Id<MediaItem>.New(), Guid.NewGuid(), PackageConflictKind.Favorite, IncomingFlag: true);

        Assert.Empty(await target.Library.PackageMerger.TakeIncomingAsync([conflict], Token));
    }

    [Fact]
    public async Task Cancel_RollsBackEverythingMergedBefore()
    {
        var (from, to) = await PairAsync();
        var (from2, to2) = await PairAsync(2);
        await EditAsync(source, from, DescriptiveField.Title, "Merged", T0.AddDays(1));
        await WriteAsync();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var pairs = new AfterFirst([new(from.Id.Value, to.Id), new(from2.Id.Value, to2.Id)], cancel.Cancel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => target.Library.PackageMerger.MergeAsync(PackagePath, pairs, cancellationToken: cancel.Token));

        Assert.Null((await target.Library.Metadata.GetAsync(to.Id, Token)).GetUserValue(DescriptiveField.Title));
    }

    [Fact]
    public async Task ClearedUserValue_TargetHasNone_IsAddedEmpty()
    {
        var (from, to) = await PairAsync();
        await EditAsync(source, from, DescriptiveField.Title, string.Empty, T0.AddDays(1));

        await MergeAsync((from, to));

        Assert.Equal(string.Empty, (await target.Library.Metadata.GetAsync(to.Id, Token)).GetUserValue(DescriptiveField.Title)!.Value.Text);
    }

    [Fact]
    public async Task SuggestionLink_ToARunTheLibraryAlreadyHas_IsKept_AndToOneThatDidNotComeAlong_IsDropped()
    {
        var (from, to) = await PairAsync();
        var (from2, to2) = await PairAsync(2);
        await source.Library.Models.AddAsync(target.Model, Token);
        await EditAsync(source, from, DescriptiveField.Description, "Mine", T0);
        await EditAsync(source, from2, DescriptiveField.Description, "Mine", T0);
        var shared = await ApplyRunAsync(source, from, T0.AddDays(1), "Suggested", [], model: target.Model);
        await ApplyRunAsync(target, to, T0.AddDays(1), "Suggested", [], id: shared.Id);
        await ApplyRunAsync(source, from2, T0.AddDays(1), "Older", []);
        await ApplyRunAsync(target, to2, T0.AddDays(2), "Newer", []);

        await MergeAsync((from, to), (from2, to2));

        Assert.Equal(shared.Id, (await target.Library.Metadata.GetAsync(to.Id, Token)).GetUserValue(DescriptiveField.Description)!.SuggestionRunId);
        Assert.Null((await target.Library.Metadata.GetAsync(to2.Id, Token)).GetUserValue(DescriptiveField.Description)!.SuggestionRunId);
    }

    [Fact]
    public async Task IncomingTagOrTombstone_AnswersTheLibrarysSuggestionOfThatTag()
    {
        var (from, to) = await PairAsync();
        await ApplyRunAsync(target, to, T0.AddDays(1), "Old", []);
        await ApplyRunAsync(target, to, T0.AddDays(2), "New", ["beach", "dog", "sea"]);
        Assert.Equal(3, (await target.Library.Metadata.GetAsync(to.Id, Token)).TagSuggestions.Count);
        await TagAsync(source, from, "beach", T0.AddDays(3));
        await RejectAsync(source, from, "dog", T0.AddDays(3));

        await MergeAsync((from, to));

        Assert.Equal("sea", Assert.Single((await target.Library.Metadata.GetAsync(to.Id, Token)).TagSuggestions).Tag.Value);
    }

    [Fact]
    public async Task IncomingTombstone_OlderThanTheLibrarysTag_IsIgnored()
    {
        var (from, to) = await PairAsync();
        await RejectAsync(source, from, "dog", T0.AddDays(1));
        await TagAsync(target, to, "dog", T0.AddDays(3));

        var result = await MergeAsync((from, to));

        Assert.Equal(["dog"], await UserTagsAsync(to));
        Assert.Empty((await target.Library.Metadata.GetAsync(to.Id, Token)).Rejections);
        Assert.Empty(result.Changes);
        Assert.Empty(result.Conflicts);
    }

    [Fact]
    public async Task AiRun_CompletedAtTheSameTime_IsIgnored()
    {
        var (from, to) = await PairAsync();
        var own = await ApplyRunAsync(target, to, T0.AddDays(2), "Mine", []);
        await ApplyRunAsync(source, from, T0.AddDays(2), "Theirs", []);

        var result = await MergeAsync((from, to));

        Assert.Equal(own.Id, Assert.Single((await target.Library.Metadata.GetAsync(to.Id, Token)).Runs).Id);
        Assert.Empty(result.Changes);
    }

    [Fact]
    public async Task AiRun_WithAnotherValueThanTheUsers_KeepsTheUsersAndFlagsASuggestion()
    {
        var (from, to) = await PairAsync();
        await EditAsync(target, to, DescriptiveField.Description, "Mine", T0);
        var run = await ApplyRunAsync(source, from, T0.AddDays(1), "Suggested", []);

        await MergeAsync((from, to));

        var value = (await target.Library.Metadata.GetAsync(to.Id, Token)).GetUserValue(DescriptiveField.Description)!;
        Assert.Equal("Mine", value.Value.Text);
        Assert.Equal(run.Id, value.SuggestionRunId);
    }

    [Fact]
    public async Task SameAiRun_RejectedInTheLibrary_StaysRejected()
    {
        var (from, to) = await PairAsync();
        await source.Library.Models.AddAsync(target.Model, Token);
        var run = await ApplyRunAsync(target, to, T0.AddDays(1), "Same", []);
        await ApplyRunAsync(source, from, T0.AddDays(1), "Same", [], model: target.Model, id: run.Id);
        await target.Library.Metadata.UpdateAsync(to.Id, metadata => metadata.RejectActiveRun("caption", T0.AddDays(2)), Token);

        await MergeAsync((from, to));

        Assert.Equal(T0.AddDays(2), Assert.Single((await target.Library.Metadata.GetAsync(to.Id, Token)).Runs).RejectedAt);
    }

    [Fact]
    public async Task Model_IsMatchedByFileHash_WhateverItsName()
    {
        var (from, to) = await PairAsync();
        var theirs = ModelRegistration.Create("local", "their-name", "1", "ABC", null, T0);
        var ours = ModelRegistration.Create("local", "our-name", "2", "abc", null, T0);
        await source.Library.Models.AddAsync(theirs, Token);
        await target.Library.Models.AddAsync(ours, Token);
        await ApplyRunAsync(source, from, T0.AddDays(1), "Caption", [], model: theirs);

        await MergeAsync((from, to));

        Assert.Equal(ours.Id, (await target.Library.Metadata.GetAsync(to.Id, Token)).GetActiveRun("caption")!.ModelId);
        Assert.Equal(2, (await target.Library.Models.GetAllAsync(Token)).Count);
    }

    [Fact]
    public async Task ReviewedPackageItem_ShownExactlyAsReviewed_StaysReviewed()
    {
        var (from, to) = await PairAsync(sourceChange: item => item.MarkReviewed(ReviewOutcome.Edited, T0.AddDays(2)));
        await ApplyRunAsync(source, from, T0, "A cat", ["cat", "sofa"]);
        await RejectAsync(source, from, "sofa", T0.AddDays(1));
        await EditAsync(source, from, DescriptiveField.Title, "New here", T0.AddDays(1));

        var result = await MergeAsync((from, to));

        var merged = (await target.Library.Items.GetAsync(to.Id, Token))!;
        Assert.Equal((ReviewStatus.Reviewed, ReviewOutcome.Edited, T0.AddDays(2)), (merged.ReviewStatus, merged.ReviewOutcome, merged.ReviewStatusChangedAt));
        Assert.Empty(result.ReturnedToReview);
    }

    // The package's review time is later than the merge: the two devices' clocks differ.
    [Fact]
    public async Task ReviewedPackageItem_MixedWithTheLibrarysValues_GoesBackToUnreviewed_AndStaysSoOnARepeat()
    {
        var (from, to) = await PairAsync(sourceChange: item => item.MarkReviewed(ReviewOutcome.Edited, T0.AddDays(50)));
        await EditAsync(source, from, DescriptiveField.Title, "New here", T0.AddDays(1));
        await TagAsync(target, to, "mine", T0);

        var first = await MergeAsync((from, to));
        var again = await MergeAsync((from, to));

        Assert.Equal([to.Id], first.ReturnedToReview);
        Assert.Empty(again.Changes);
        var merged = (await target.Library.Items.GetAsync(to.Id, Token))!;
        Assert.Equal((ReviewStatus.Unreviewed, (ReviewOutcome?)null), (merged.ReviewStatus, merged.ReviewOutcome));
    }

    [Theory]
    [InlineData(3, true)] // the library's staged run is later: it stays for the user to decide
    [InlineData(1, false)]
    public async Task AiRun_NewerThanTheActiveOne_IsAppliedOnlyWhenNoLaterRunIsStaged(int stagedDay, bool expectStaged)
    {
        var (from, to) = await PairAsync();
        var own = await ApplyRunAsync(target, to, T0, "Active", []);
        var staged = new AnalysisRun(
            Id<AnalysisRun>.New(), to.Id, "caption", target.Model.ProviderId, target.Model.Id, "1", null,
            T0.AddDays(stagedDay), T0.AddDays(stagedDay), AnalysisRunStatus.Completed, null, isActive: false, rejectedAt: null);
        await target.Library.Metadata.UpdateAsync(
            to.Id,
            metadata => metadata.StageRun(staged, [AiFieldValue.For(staged, DescriptiveField.Description, FieldValue.FromText("Staged"), 0.9, T0)], []),
            Token);
        var incoming = await ApplyRunAsync(source, from, T0.AddDays(2), "Theirs", []);

        await MergeAsync((from, to));

        var metadata = await target.Library.Metadata.GetAsync(to.Id, Token);
        Assert.Equal(expectStaged ? staged.Id : null, metadata.GetStagedRun("caption")?.Id);
        Assert.Equal(expectStaged ? own.Id : incoming.Id, metadata.GetActiveRun("caption")!.Id);
    }

    [Fact]
    public async Task TakeIncoming_OfTwoChoicesForOneField_TakesTheOneChangedLast()
    {
        var (from, to) = await PairAsync();
        PackageMergeConflict Title(string text, int day) => new(
            to.Id, from.Id.Value, PackageConflictKind.UserValue, DescriptiveField.Title, Incoming: FieldValue.FromText(text), IncomingChangedAt: T0.AddDays(day));

        await target.Library.PackageMerger.TakeIncomingAsync([Title("Later", 2), Title("Earlier", 1)], Token);

        Assert.Equal("Later", (await target.Library.Metadata.GetAsync(to.Id, Token)).GetUserValue(DescriptiveField.Title)!.Value.Text);
    }

    [Theory]
    [InlineData("review_status = 'Postponed'")]
    [InlineData("review_outcome = 'Delegated'")]
    public async Task UnknownReviewStatusOrOutcome_OfANewerFormat_KeepsTheLibrarysAndIsCounted(string change)
    {
        var (from, to) = await PairAsync(
            sourceChange: item => item.MarkReviewed(ReviewOutcome.Edited, T0.AddDays(5)),
            targetChange: item => item.MarkReviewed(ReviewOutcome.Accepted, T0.AddDays(1)));
        await WriteAsync();
        await ExecuteAsync("UPDATE items SET " + change);

        var result = await target.Library.PackageMerger.MergeAsync(PackagePath, [new(from.Id.Value, to.Id)], cancellationToken: Token);

        var kept = (await target.Library.Items.GetAsync(to.Id, Token))!;
        Assert.Equal((ReviewStatus.Reviewed, ReviewOutcome.Accepted), (kept.ReviewStatus, kept.ReviewOutcome));
        Assert.Equal(1, result.SkippedRows);
    }

    [Fact]
    public async Task UnknownTagSource_OfANewerFormat_IsCountedOnce()
    {
        var (from, to) = await PairAsync();
        await ApplyRunAsync(source, from, T0.AddDays(1), "Caption", []);
        await TagAsync(source, from, "beach", T0.AddDays(1));
        await WriteAsync();
        await ExecuteAsync("UPDATE tag_assignments SET source = 'Cloud'");

        var result = await target.Library.PackageMerger.MergeAsync(PackagePath, [new(from.Id.Value, to.Id)], cancellationToken: Token);

        Assert.Equal(1, result.SkippedRows);
        Assert.Empty(await UserTagsAsync(to));
    }

    [Fact]
    public async Task ItemsOwnFacts_StayTheLibrarys()
    {
        var (from, to) = await PairAsync(sourceChange: item => Favorite(item, true, 1));
        var before = (await target.Library.Items.GetAsync(to.Id, Token))!;

        await MergeAsync((from, to));

        var after = (await target.Library.Items.GetAsync(to.Id, Token))!;
        Assert.Equal(
            (before.FolderId, before.Path, before.SizeBytes, before.ImportedAt, before.Status),
            (after.FolderId, after.Path, after.SizeBytes, after.ImportedAt, after.Status));
    }

    private static void Favorite(MediaItem item, bool favorite, int? day)
    {
        if (day is { } changed)
        {
            item.SetFavorite(!favorite, T0);
            item.SetFavorite(favorite, T0.AddDays(changed));
        }
        else
        {
            // No change time: as before schema 2, or never changed.
            typeof(MediaItem).GetProperty(nameof(MediaItem.IsFavorite))!.SetValue(item, favorite);
        }
    }

    private static Task EditAsync(LibraryTestBed bed, MediaItem item, DescriptiveField field, string text, DateTimeOffset at) =>
        bed.Library.Metadata.UpdateAsync(item.Id, metadata => metadata.EditValue(field, FieldValue.FromText(text), at), Token);

    private static Task TagAsync(LibraryTestBed bed, MediaItem item, string tag, DateTimeOffset at) =>
        bed.Library.Metadata.UpdateAsync(item.Id, metadata => metadata.AddTag(TagName.From(tag), at), Token);

    private static Task RejectAsync(LibraryTestBed bed, MediaItem item, string tag, DateTimeOffset at) =>
        bed.Library.Metadata.UpdateAsync(item.Id, metadata => metadata.RejectTag(TagName.From(tag), at), Token);

    private static Task TechnicalAsync(LibraryTestBed bed, MediaItem item, string title) =>
        bed.Library.Metadata.UpdateAsync(
            item.Id,
            metadata => metadata.SetTechnicalValues([new TechnicalFieldValue(item.Id, DescriptiveField.Title, FieldValue.FromText(title), T0)]),
            Token);

    private static async Task<AnalysisRun> ApplyRunAsync(
        LibraryTestBed bed,
        MediaItem item,
        DateTimeOffset completedAt,
        string text,
        string[] tags,
        ModelRegistration? model = null,
        Id<AnalysisRun>? id = null,
        string analyzer = "caption",
        DescriptiveField field = DescriptiveField.Description)
    {
        model ??= bed.Model;
        var run = new AnalysisRun(
            id ?? Id<AnalysisRun>.New(), item.Id, analyzer, model.ProviderId, model.Id, model.Version, null,
            completedAt.AddMinutes(-1), completedAt, AnalysisRunStatus.Completed, null, isActive: false, rejectedAt: null);
        await bed.Library.Metadata.UpdateAsync(
            item.Id,
            metadata => metadata.ApplyRun(
                run,
                [AiFieldValue.For(run, field, FieldValue.FromText(text), 0.9, completedAt)],
                [.. tags.Select(tag => TagAssignment.Ai(run, TagName.From(tag), 0.8, completedAt))],
                1),
            Token);
        return run;
    }

    private async Task<(MediaItem From, MediaItem To)> PairAsync(
        int number = 1,
        Action<MediaItem>? sourceChange = null,
        Action<MediaItem>? targetChange = null)
    {
        var from = source.NewItem(number);
        var to = target.NewItem(number);
        sourceChange?.Invoke(from);
        targetChange?.Invoke(to);
        await source.Library.Items.AddAsync(from, Token);
        await target.Library.Items.AddAsync(to, Token);
        return (from, to);
    }

    private async Task<List<string>> UserTagsAsync(MediaItem item) =>
        [.. (await target.Library.Metadata.GetAsync(item.Id, Token)).Tags
            .Where(tag => tag.Source == MetadataSource.User)
            .Select(tag => tag.Tag.Value)
            .Order(StringComparer.Ordinal)];

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "SQL from the tests' constants.")]
    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={PackagePath};Pooling=False");
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        Assert.NotEqual(0, await command.ExecuteNonQueryAsync(Token));
    }

    private Task WriteAsync() => source.Library.PackageWriter.WriteAsync(LibraryPackageOptions.Default, PackagePath, cancellationToken: Token);

    private async Task<PackageMergeResult> MergeAsync(params (MediaItem From, MediaItem To)[] pairs)
    {
        await WriteAsync();
        return await target.Library.PackageMerger.MergeAsync(
            PackagePath,
            [.. pairs.Select(pair => new PackageMergePair(pair.From.Id.Value, pair.To.Id))],
            cancellationToken: Token);
    }

    // Acts once the first pair is merged, so the second pair stops the merge mid-transaction.
    private sealed class AfterFirst(IReadOnlyList<PackageMergePair> pairs, Action act) : IReadOnlyList<PackageMergePair>
    {
        public int Count => pairs.Count;

        public PackageMergePair this[int index] => pairs[index];

        public IEnumerator<PackageMergePair> GetEnumerator()
        {
            for (var index = 0; index < pairs.Count; index++)
            {
                if (index == 1)
                {
                    act();
                }

                yield return pairs[index];
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
