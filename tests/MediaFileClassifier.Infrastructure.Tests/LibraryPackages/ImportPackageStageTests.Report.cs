using System.Globalization;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Tests.Search;
using MediaFileClassifier.UseCases.LibraryPackages.ImportReport;
using MediaFileClassifier.UseCases.LibraryPackages.ResolveImport;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

// What the Report page reads beside the stored report (E07-S09-T04).
public sealed partial class ImportPackageStageTests
{
    private const string At = "2026-11-01T00:00:00.0000000Z";

    private const string Later = "2026-11-02T00:00:00.0000000Z";

    private Task<PackageReviewDetails> DetailsAsync(params Guid[] ids) =>
        new GetPackageReviewDetailsQueryHandler(new TestSession(Library), reader: set.Reader()).Handle(new GetPackageReviewDetailsQuery(ids), Token);

    private Task<IReadOnlyList<ImportConflictEntry>> ConflictsAsync() =>
        new GetImportConflictsQueryHandler(new TestSession(Library)).Handle(new GetImportConflictsQuery(), Token);

    [Fact]
    public async Task ReviewDetails_CountTheCurrentTagsAndPreferTheUsersDescription()
    {
        await DescribeInPackageAsync("name.jpg", userDescription: true);
        await DescribeInPackageAsync("look.jpg", userDescription: false);
        await RunAsync();

        var details = await DetailsAsync(Package("name.jpg"), Package("look.jpg"), Guid.NewGuid());

        Assert.Equal(PackageResolveOutcome.Done, details.Outcome);
        Assert.Equal(2, details.Items.Count);

        // "mine" (user), "seen" (current run), "camera" (technical): not the old run's, the rejected run's or the removed one.
        Assert.Equal(new PackageItemDetails(3, "typed"), details.Items[Package("name.jpg")]);
        Assert.Equal(new PackageItemDetails(3, "from the current run"), details.Items[Package("look.jpg")]);
    }

    [Theory]
    [InlineData("missing", PackageResolveOutcome.PackageCopyMissing)]
    [InlineData("resized", PackageResolveOutcome.PackageCopyChanged)]
    [InlineData("overwritten", PackageResolveOutcome.PackageCopyChanged)]
    public async Task ReviewDetails_WithoutTheImportedPackage_SayWhy(string damage, PackageResolveOutcome expected)
    {
        await RunAsync();
        var copy = Layout.ImportedPackagePath;
        switch (damage)
        {
            case "missing":
                File.Delete(copy);
                break;
            case "resized":
                await File.AppendAllTextAsync(copy, "more", Token);
                break;
            default:
                await File.WriteAllBytesAsync(copy, new byte[new FileInfo(copy).Length], Token);
                break;
        }

        var details = await DetailsAsync(Package("name.jpg"));

        Assert.Equal(expected, details.Outcome);
        Assert.Empty(details.Items);
    }

    [Fact]
    public async Task ReviewDetails_WithoutAReport_SayNoReport() =>
        Assert.Equal(PackageResolveOutcome.NoReport, (await DetailsAsync(Package("name.jpg"))).Outcome);

    [Fact]
    public async Task ReviewDetails_UnreadableValueInTheCopy_SaysTheCopyChanged()
    {
        await DescribeInPackageAsync("name.jpg", userDescription: true);
        await RunAsync();
        var copy = Layout.ImportedPackagePath;
        var size = new FileInfo(copy).Length;

        // The same length, so only reading it shows the damage.
        await ExecuteAsync(copy, $"UPDATE analysis_runs SET completed_at = '{new string('x', Later.Length)}' WHERE completed_at = '{Later}'");
        Assert.Equal(size, new FileInfo(copy).Length);

        Assert.Equal(PackageResolveOutcome.PackageCopyChanged, (await DetailsAsync(Package("name.jpg"))).Outcome);
    }

    [Fact]
    public async Task ReviewDetails_WhileAnImportIsUnfinished_DoNotOpenTheCopy()
    {
        await RunAsync();
        await StartWithStageAsync();
        await EnqueueImportAsync();

        var details = await new GetPackageReviewDetailsQueryHandler(new TestSession(Library), set.Reader())
            .Handle(new GetPackageReviewDetailsQuery([Package("name.jpg")]), Token);

        Assert.Equal(PackageResolveOutcome.ImportRunning, details.Outcome);
    }

    [Fact]
    public async Task Conflicts_ShowTheLibrarysValueAsItIsNow()
    {
        await ConflictOnFavoriteInPackageAsync("beach.jpg");
        await RunAsync();

        var before = Assert.Single(await ConflictsAsync());
        await ExecuteAsync("UPDATE media_item SET is_favorite = 1");
        var after = Assert.Single(await ConflictsAsync());

        Assert.Equal(PackageConflictKind.Favorite, before.Conflict.Kind);
        Assert.Equal((Target("beach").Id, false, true), (before.Item!.Id, before.CurrentFlag, after.CurrentFlag));
    }

    [Fact]
    public async Task Conflicts_ItemRemovedSince_HasNoItem()
    {
        await ConflictOnFavoriteInPackageAsync("beach.jpg");
        await RunAsync();
        var gone = await Library.Items.GetAsync(Target("beach").Id, Token);
        gone!.ChangeStatus(MediaItemStatus.Excluded, set.Target.Clock.GetUtcNow(), "Removed by the user");
        await Library.Items.UpdateAsync(gone, Token);

        var entry = Assert.Single(await ConflictsAsync());

        Assert.Null(entry.Item);
        Assert.Null(entry.CurrentFlag);
    }

    // An item with a user, a technical and a current AI tag, one of each that must not count, and a description.
    private async Task DescribeInPackageAsync(string name, bool userDescription)
    {
        var item = FormattableString.Invariant($"(SELECT id FROM items WHERE path = 'album/{name}')");
        var model = "x'" + new string('1', 32) + "'";
        var prefix = name[0] == 'n' ? "a" : "b";
        string Run(int number) => string.Create(CultureInfo.InvariantCulture, $"x'{prefix}{number}{new string('0', 30)}'");
        string Tag(string tag, string source, string run) =>
            $"INSERT INTO tag_assignments (item_id, tag, source, run_id, other_form_derived, created_at) VALUES ({item}, '{tag}', '{source}', {run}, 0, '{At}');";
        string AnalysisRun(int number, string analyzer, string completed, string rejected) =>
            $"INSERT INTO analysis_runs VALUES ({Run(number)}, {item}, '{analyzer}', 'p', {model}, NULL, NULL, '{At}', '{completed}', {rejected});";
        string Value(int number, string text) =>
            $"INSERT INTO ai_field_values VALUES ({Run(number)}, {item}, 'Description', '{text}', 0, NULL, {model}, NULL, '{At}');";

        var sql = $"INSERT OR IGNORE INTO model_registrations (id, provider_id, model_name, registered_at) VALUES ({model}, 'p', 'm', '{At}');"
            + $"DELETE FROM tag_assignments WHERE item_id = {item}; DELETE FROM user_field_values WHERE item_id = {item};"
            + $"DELETE FROM ai_field_values WHERE item_id = {item}; DELETE FROM analysis_runs WHERE item_id = {item};"
            + AnalysisRun(1, "tags", At, "NULL") + AnalysisRun(2, "tags", Later, "NULL") + AnalysisRun(3, "other", At, $"'{Later}'")
            + Value(1, "from an old run") + Value(2, "from the current run")
            + Tag("mine", "User", "NULL") + Tag("camera", "Technical", "NULL") + Tag("removed", "User", "NULL")
            + Tag("seen", "AI", Run(2)) + Tag("mine", "AI", Run(2)) + Tag("old", "AI", Run(1)) + Tag("refused", "AI", Run(3))
            + $"INSERT INTO tag_rejections (item_id, tag, rejected_at) VALUES ({item}, 'removed', '{At}');";
        if (userDescription)
        {
            sql += $"INSERT INTO user_field_values (item_id, field, value, is_list, origin, updated_at) VALUES ({item}, 'Description', 'typed', 0, 'Edited', '{At}');";
        }

        await ExecuteAsync(set.PackagePath, sql);
    }
}
