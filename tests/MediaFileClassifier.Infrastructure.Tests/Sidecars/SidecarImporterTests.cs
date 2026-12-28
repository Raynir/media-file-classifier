using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Sidecars;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Sidecars;

namespace MediaFileClassifier.Infrastructure.Tests.Sidecars;

/// <summary>
/// Tests for <see cref="SidecarImporter"/> with real files, a real library and the real synchronizer.
/// </summary>
public sealed class SidecarImporterTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Import_TakesKeywordsAndTexts_AsOneLineOfHistory()
    {
        await using var bed = await SidecarTestBed.CreateAsync(enabled: false);
        var item = await bed.AddAsync("a.jpg");
        bed.WriteSidecar("a.jpg.xmp", ["Sea", "New_York"], "Harbor", "Boats at noon");

        await bed.ImportAsync(item);

        var metadata = await bed.Library.Metadata.GetAsync(item.Id, Token);
        Assert.Equal(["New_York", "Sea"], await bed.UserTagsAsync(item));
        Assert.Equal("Harbor", metadata.GetUserValue(DescriptiveField.Title)?.Value.Text);
        Assert.Equal("Boats at noon", metadata.GetUserValue(DescriptiveField.Description)?.Value.Text);
        var entry = Assert.Single((await bed.Library.MetadataHistory.GetItemHistoryAsync(item.Id, null, 10, Token)).Entries);
        Assert.Equal((MetadataOperationKind.Import, "a.jpg.xmp"), (entry.Operation.Kind, entry.Operation.Detail?.Name));
    }

    [Fact]
    public async Task Import_WithSidecarsOn_LeavesTheSidecarAsItIs()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var item = await bed.AddAsync("a.jpg");
        bed.WriteSidecar("a.jpg.xmp", ["Sea", "New_York", "#tag"], "Harbor", "Boats\nat noon");
        var before = await File.ReadAllBytesAsync(bed.PathOf("a.jpg.xmp"), Token);

        await bed.ImportAsync(item);

        // The import is an edit, so the synchronizer looks at the file once, finds nothing to do and doesn't go on.
        Assert.InRange(bed.Writer.Writes, 1, 2);
        Assert.Equal(before, await File.ReadAllBytesAsync(bed.PathOf("a.jpg.xmp"), Token));
        var writes = bed.Writer.Writes;
        await bed.RestartAsync();
        Assert.Equal(writes, bed.Writer.Writes);
    }

    [Fact]
    public async Task Import_ThenRemovingAKeyword_TakesItOutOfTheSidecar()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        var item = await bed.AddAsync("a.jpg");
        bed.WriteSidecar("a.jpg.xmp", ["sea", "sky"]);
        await bed.ImportAsync(item);

        await bed.EditAndWriteAsync(item, new MetadataEdit.RemoveTag(TagName.From("sea")));

        Assert.Equal(["sky"], bed.TagsOf("a.jpg"));
    }

    [Fact]
    public async Task Import_Again_DoesNotBringBackWhatTheUserRemoved()
    {
        await using var bed = await SidecarTestBed.CreateAsync(enabled: false);
        var item = await bed.AddAsync("a.jpg");
        bed.WriteSidecar("a.jpg.xmp", ["sea", "sky", "sun"], "Harbor");
        await bed.ImportAsync(item);
        await bed.EditAsync([item], new MetadataEdit.RemoveTag(TagName.From("sea")), new MetadataEdit.RejectTag(TagName.From("sun")), new MetadataEdit.RevertField(DescriptiveField.Title));

        // As after an interruption: the item isn't stored as imported yet.
        await bed.ImportAsync(item);

        Assert.Equal(["sky"], await bed.UserTagsAsync(item));
        Assert.Null((await bed.Library.Metadata.GetAsync(item.Id, Token)).GetUserValue(DescriptiveField.Title));
    }

    [Theory]
    [InlineData("a.xmp")]
    [InlineData("a.cr2.xmp")]
    public async Task Import_TheRawOfAKnownJpeg_DoesNotBringBackWhatTheUserRemoved(string sidecar)
    {
        await using var bed = await SidecarTestBed.CreateAsync(enabled: false);
        var jpeg = await bed.AddAsync("a.jpg");
        bed.WriteSidecar("a.xmp", ["sea", "sky"]);
        await bed.ImportAsync(jpeg);
        await bed.EditAsync([jpeg], new MetadataEdit.RemoveTag(TagName.From("sea")));
        var raw = await bed.AddAsync("A.cr2");
        bed.WriteSidecar(sidecar, ["sea", "sky", "sun"]);

        await bed.ImportAsync(raw);
        await bed.PairAsAppAsync(raw, jpeg);

        Assert.Equal(["sky", "sun"], await bed.UserTagsAsync(jpeg));
    }

    [Fact]
    public async Task Import_ATagThatOnlyALaterAnalysisDropped_IsTaken()
    {
        await using var bed = await SidecarTestBed.CreateAsync(enabled: false);
        var jpeg = await bed.AddAsync("a.jpg");
        await bed.AnalyzeAsync(jpeg, "dog");
        await bed.AnalyzeAsync(jpeg, "cat");
        Assert.Contains(MetadataKey.Of(TagName.From("dog")), (await bed.Library.SidecarChanges.ReadKeysAsync([jpeg.Id], 0, Token))[jpeg.Id]);
        var raw = await bed.AddAsync("a.cr2");
        bed.WriteSidecar("a.cr2.xmp", ["dog"]);

        await bed.ImportAsync(raw);

        Assert.Equal(["dog"], await bed.UserTagsAsync(raw));
    }

    [Fact]
    public async Task Import_AFileWithALongerName_IsNotTheSamePhoto()
    {
        await using var bed = await SidecarTestBed.CreateAsync(enabled: false);
        var other = await bed.AddAsync("a.edit.jpg");
        await bed.EditAsync([other], new MetadataEdit.AddTag("sea"));
        await bed.EditAsync([other], new MetadataEdit.RemoveTag(TagName.From("sea")));
        var item = await bed.AddAsync("a.jpg");
        bed.WriteSidecar("a.jpg.xmp", ["sea"]);

        await bed.ImportAsync(item);

        Assert.Equal(["sea"], await bed.UserTagsAsync(item));
    }

    [Fact]
    public async Task Import_BothFilesOfAPair_JoinTheirKeywords()
    {
        await using var bed = await SidecarTestBed.CreateAsync(enabled: false);
        var items = await bed.AddAsync(["a.cr2", "a.jpg"]);
        bed.WriteSidecar("a.cr2.xmp", ["raw"], "From the RAW", "Only the RAW has it");
        bed.WriteSidecar("a.jpg.xmp", ["jpeg"], "From the JPEG");

        await bed.ImportAsync(items[0]);
        await bed.ImportAsync(items[1]);
        await bed.PairAsAppAsync(items[0], items[1]);

        var metadata = await bed.Library.Metadata.GetAsync(items[1].Id, Token);
        Assert.Equal(["jpeg", "raw"], await bed.UserTagsAsync(items[1]));
        Assert.Equal("From the JPEG", metadata.GetUserValue(DescriptiveField.Title)?.Value.Text);
        Assert.Equal("Only the RAW has it", metadata.GetUserValue(DescriptiveField.Description)?.Value.Text);
    }

    [Fact]
    public async Task Import_FollowsTheLibrarysTagRules()
    {
        await using var bed = await SidecarTestBed.CreateAsync(enabled: false);
        await bed.Library.TagRules.UpdateAsync(
            rules => rules.Merge([TagName.From("beach")], TagName.From("seaside"), null, LibraryTestBedStart).Block([TagName.From("junk")], LibraryTestBedStart), Token);
        var item = await bed.AddAsync("a.jpg");
        bed.WriteSidecar("a.jpg.xmp", ["Beach", "junk", "sky"]);

        await bed.ImportAsync(item);

        Assert.Equal(["seaside", "sky"], await bed.UserTagsAsync(item));
    }

    [Fact]
    public async Task Import_KeepsTheUsersOwnValues()
    {
        await using var bed = await SidecarTestBed.CreateAsync(enabled: false);
        var item = await bed.AddAsync("a.jpg");
        await bed.EditAsync([item], new MetadataEdit.SetField(DescriptiveField.Title, FieldValue.FromText("Mine")), new MetadataEdit.AddTag("sea"));
        bed.WriteSidecar("a.jpg.xmp", ["SEA", "sky"], "Theirs");

        await bed.ImportAsync(item);

        Assert.Equal(["sea", "sky"], await bed.UserTagsAsync(item));
        Assert.Equal("Mine", (await bed.Library.Metadata.GetAsync(item.Id, Token)).GetUserValue(DescriptiveField.Title)?.Value.Text);
    }

    [Fact]
    public async Task Import_ValuesTheAppCannotHold_AreLeftOut()
    {
        await using var bed = await SidecarTestBed.CreateAsync(enabled: false);
        var item = await bed.AddAsync("a.jpg");
        bed.WriteSidecar(
            "a.jpg.xmp",
            ["Paris, France", new string('x', MetadataLimits.TagLength + 1), "...", .. Enumerable.Range(0, MetadataLimits.UserTagsPerItem + 5).Select(i => $"tag {i}")],
            new string('t', MetadataLimits.TitleLength + 1),
            "Fine");

        await bed.ImportAsync(item);

        var tags = await bed.UserTagsAsync(item);
        Assert.Equal(MetadataLimits.UserTagsPerItem, tags.Count);
        Assert.All(tags, tag => Assert.StartsWith("tag ", tag, StringComparison.Ordinal));
        var metadata = await bed.Library.Metadata.GetAsync(item.Id, Token);
        Assert.Null(metadata.GetUserValue(DescriptiveField.Title));
        Assert.Equal("Fine", metadata.GetUserValue(DescriptiveField.Description)?.Value.Text);
    }

    [Fact]
    public async Task Import_SwitchedOff_ReadsNothing()
    {
        await using var bed = await SidecarTestBed.CreateAsync();
        await bed.Library.UpdateSettingsAsync(settings => settings with { ReadsSidecars = false }, Token);
        var item = await bed.AddAsync("a.jpg");
        var reader = new ScriptedReader(() => Read("sea"));

        await bed.ImportAsync(item, reader);

        Assert.Equal(0, reader.Reads);
    }

    [Fact]
    public async Task Import_AFileImportedBefore_IsNotReadAgain()
    {
        await using var bed = await SidecarTestBed.CreateAsync(enabled: false);
        var item = await bed.AddAsync("a.jpg");
        var reader = new ScriptedReader(() => Read("sea"));
        item.ChangeStatus(MediaItemStatus.Error, bed.LibraryBed.Clock.Tick());

        // It failed at its first import, so the retry is still the first one.
        await bed.ImportAsync(item, reader);
        Assert.Equal(1, reader.Reads);

        await bed.Library.Items.ReplaceTechnicalMetadataAsync(new TechnicalMetadata { ItemId = item.Id, ExtractedAt = LibraryTestBedStart }, Token);
        await bed.ImportAsync(item, reader);
        Assert.Equal(1, reader.Reads);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(SidecarImporter.MaxAttempts, false)]
    public async Task Import_ASidecarInUse_IsTriedAgain(int failures, bool isRead)
    {
        await using var bed = await SidecarTestBed.CreateAsync(enabled: false);
        var item = await bed.AddAsync("a.jpg");
        var left = failures;
        var reader = new ScriptedReader(() => left-- > 0 ? new SidecarReadResult(SidecarReadStatus.InUse, "a.jpg.xmp") : Read("sea"));

        await bed.ImportAsync(item, reader);

        Assert.Equal(isRead ? ["sea"] : [], await bed.UserTagsAsync(item));
        Assert.Equal(Math.Min(failures + 1, SidecarImporter.MaxAttempts), reader.Reads);
    }

    [Fact]
    public async Task Import_AReaderThatThrows_DoesNotFail()
    {
        await using var bed = await SidecarTestBed.CreateAsync(enabled: false);
        var item = await bed.AddAsync("a.jpg");

        await bed.ImportAsync(item, new ScriptedReader(() => throw new IOException("The drive is gone.")));

        Assert.Empty(await bed.UserTagsAsync(item));
    }

    private static DateTimeOffset LibraryTestBedStart => DataAccess.LibraryTestBed.Start;

    private static SidecarReadResult Read(params string[] keywords) => new(SidecarReadStatus.Read, "a.jpg.xmp") { Keywords = keywords };

    private sealed class ScriptedReader(Func<SidecarReadResult> read) : ISidecarReader
    {
        public int Reads { get; private set; }

        public Task<SidecarReadResult> ReadAsync(string mediaPath, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult(read());
        }
    }
}
