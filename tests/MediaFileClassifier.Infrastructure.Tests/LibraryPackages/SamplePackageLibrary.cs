using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Embeddings;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Searches;
using MediaFileClassifier.Domain.Transcripts;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;

namespace MediaFileClassifier.Infrastructure.Tests.LibraryPackages;

/// <summary>
/// The sample library of the package tests (E07-S08-T01): one of every kind of exported data, and the data that must
/// stay home (an excluded item, inactive and staged runs, a cover file, paths in the raw metadata).
/// </summary>
internal sealed class SamplePackageLibrary : IAsyncDisposable
{
    private SamplePackageLibrary(LibraryTestBed bed)
    {
        Bed = bed;
        bed.ChecksHistory = false; // The rows are written straight into the tables.
    }

    public LibraryTestBed Bed { get; }

    /// <summary>Gets the active search model, an image embedding model (<see cref="LibraryTestBed.Model"/>).</summary>
    public ModelRegistration SearchModel => Bed.Model;

    public ModelRegistration OtherEmbeddingModel { get; } = ModelRegistration.Create("local", "siglip", "2", "sha256:abc", 4, LibraryTestBed.Start);

    public ModelRegistration CaptionModel { get; } = ModelRegistration.Create("local", "qwen-vl", "3", null, null, LibraryTestBed.Start);

    /// <summary>Gets <c>D:\Photos</c>.</summary>
    public IndexedFolder Photos => Bed.Folder;

    public IndexedFolder Videos { get; private set; } = null!;

    public MediaItem Photo { get; private set; } = null!;

    public MediaItem NewPhoto { get; private set; } = null!;

    public MediaItem ExcludedPhoto { get; private set; } = null!;

    public MediaItem Video { get; private set; } = null!;

    public AnalysisRun ActiveCaption { get; private set; } = null!;

    public AnalysisRun OldCaption { get; private set; } = null!;

    public AnalysisRun StagedCaption { get; private set; } = null!;

    public AnalysisRun TranscriptRun { get; private set; } = null!;

    public Collection Trips { get; private set; } = null!;

    public Collection Summer { get; private set; } = null!;

    public Collection Cinema { get; private set; } = null!;

    public SavedSearch Search { get; private set; } = null!;

    /// <summary>Gets the items a whole-library package holds: all but the excluded one.</summary>
    public IReadOnlyList<MediaItem> ExportedItems => [Photo, NewPhoto, Video];

    public static async Task<SamplePackageLibrary> CreateAsync()
    {
        var bed = await LibraryTestBed.CreateAsync();
        var sample = new SamplePackageLibrary(bed);
        await sample.SeedAsync();
        return sample;
    }

    public ValueTask DisposeAsync() => Bed.DisposeAsync();

    private static AnalysisRun Run(MediaItem item, string analyzer, ModelRegistration model, bool active, bool staged = false, int minutes = 0) =>
        new(
            Id<AnalysisRun>.New(),
            item.Id,
            analyzer,
            "local",
            model.Id,
            model.Version,
            "p1",
            LibraryTestBed.Start.AddMinutes(minutes),
            LibraryTestBed.Start.AddMinutes(minutes + 1),
            AnalysisRunStatus.Completed,
            null,
            active,
            null,
            staged);

    private async Task SeedAsync()
    {
        var now = LibraryTestBed.Start;
        var token = TestContext.Current.CancellationToken;
        await Bed.Library.Models.AddAsync(OtherEmbeddingModel, token);
        await Bed.Library.Models.AddAsync(CaptionModel, token);
        await Bed.Library.UpdateSettingsAsync(settings => settings with { ActiveSearchModelId = SearchModel.Id }, token);
        Videos = IndexedFolder.Create(Bed.Library.Library.Id, @"\\nas\share\Videos", @"\\nas\share\Videos", now);
        await Bed.Library.Folders.AddAsync(Videos, token);

        Photo = Bed.NewItem(1);
        Photo.SetHashes(new FileHashes { Fingerprint = 11, ContentHash = UInt128.MaxValue - 5, PerceptualHash = 0xF0F0_0000_0000_0001UL });
        Photo.ChangeStatus(MediaItemStatus.Pending, now);
        Photo.ChangeStatus(MediaItemStatus.Indexed, now);
        Photo.SetFavorite(true, now.AddHours(1));
        Photo.MarkReviewed(ReviewOutcome.Edited, now.AddHours(2));
        NewPhoto = Bed.NewItem(2);
        ExcludedPhoto = Bed.NewItem(3);
        ExcludedPhoto.ChangeStatus(MediaItemStatus.Excluded, now, "Not wanted");
        Video = MediaItem.Discover(Videos.Id, RelativePath.From("2024/clip.mp4"), MediaType.Video, 50_000, now, now, 77, now);
        Video.ChangeStatus(MediaItemStatus.Missing, now);

        ActiveCaption = Run(Photo, "caption", CaptionModel, active: true, minutes: 10);
        OldCaption = Run(Photo, "caption", CaptionModel, active: false);
        StagedCaption = Run(Photo, "caption", CaptionModel, active: false, staged: true, minutes: 20);
        TranscriptRun = Run(Video, "transcript", CaptionModel, active: true);
        var excludedRun = Run(ExcludedPhoto, "caption", CaptionModel, active: true);

        Trips = Collection.Create("Trips", now);
        Summer = Collection.Create("Summer", Trips.Id, now);
        Summer.SetCoverItem(Photo.Id);
        Cinema = Collection.Create("Cinema", now);
        Cinema.SetCoverFile("cover-cinema.jpg");
        Search = SavedSearch.Create("Dogs", SavedSearchQuery.ForText("dog", """{"folders":["x"]}""", SortMode.Relevance, true), now);
        var imageSearch = SavedSearch.Create(
            "Like this",
            SavedSearchQuery.ForImage(@"C:\Users\me\Pictures\query.jpg", new float[] { 1, 0, 0, 0 }, SearchModel.Id, new byte[] { 1, 2, 3 }, null, SortMode.Relevance, true),
            now);

        var keyframe0 = new Keyframe(Id<Keyframe>.New(), Video.Id, 0, TimeSpan.Zero, 0, 42UL);
        var keyframe1 = new Keyframe(Id<Keyframe>.New(), Video.Id, 1, TimeSpan.FromSeconds(2.5), 75, null);
        var accepted = new RunReference(ActiveCaption.Id, "caption", CaptionModel.Id, "p1", now.AddMinutes(11));

        var connections = new LibraryConnectionFactory(Bed.Temporary.DatabasePath);
        await using (var db = await connections.CreateContextAsync(tracking: true, token))
        {
            db.MediaItems.AddRange(Photo, NewPhoto, ExcludedPhoto, Video);
            db.TechnicalMetadata.Add(new TechnicalMetadata
            {
                ItemId = Photo.Id,
                Width = 4000,
                Height = 3000,
                Duration = null,
                DateTaken = new DateTime(2024, 7, 1, 9, 30, 0, DateTimeKind.Unspecified),
                DateTakenOffset = TimeSpan.FromHours(3),
                CameraMake = "Canon",
                Location = new GeoLocation(55.75, 37.62, 150),
                RawMetadataJson = """{"SourceFile":"C:\\Users\\me\\a.jpg","Make":"Canon","Exposure":"1/250","Nested":{"Directory":"C:\\x","Comment":"saved in D:\\Private\\notes"},"List":["/home/me/a.jpg","ok"]}""",
                Warnings = [new ExtractionWarning("MetadataUnreadable", @"Couldn't read C:\Users\me\a.jpg"), new ExtractionWarning("Truncated", "fine")],
                ExtractedAt = now,
            });
            db.TechnicalFieldValues.Add(new TechnicalFieldValue(Photo.Id, DescriptiveField.Title, FieldValue.FromText("IMG_00001"), now));
            db.Keyframes.AddRange(keyframe0, keyframe1);
            db.AnalysisRuns.AddRange(ActiveCaption, OldCaption, StagedCaption, TranscriptRun, excludedRun);
            db.AiFieldValues.AddRange(
                AiFieldValue.For(ActiveCaption, DescriptiveField.Description, FieldValue.FromText("A dog").WithOtherForm("Собака"), 0.9, now),
                AiFieldValue.For(ActiveCaption, DescriptiveField.Objects, FieldValue.FromList(["dog", "grass"]), 0.8, now),
                AiFieldValue.For(OldCaption, DescriptiveField.Description, FieldValue.FromText("An old dog"), 0.5, now),
                AiFieldValue.For(StagedCaption, DescriptiveField.Description, FieldValue.FromText("A staged dog"), 0.5, now),
                AiFieldValue.For(TranscriptRun, DescriptiveField.Transcript, FieldValue.FromText("Hello there"), null, now));
            db.UserFieldValues.AddRange(
                new UserFieldValue(Photo.Id, DescriptiveField.Title, FieldValue.FromText("Dog"), UserValueOrigin.Accepted, accepted, now, ActiveCaption.Id),
                new UserFieldValue(Photo.Id, DescriptiveField.Notes, FieldValue.FromText("Notes"), UserValueOrigin.Edited, null, now, OldCaption.Id));
            db.TagAssignments.AddRange(
                TagAssignment.Technical(Photo.Id, TagName.From("canon"), now),
                TagAssignment.UserEdited(Photo.Id, TagName.From("pets"), now),
                TagAssignment.Ai(ActiveCaption, TagName.From("dog"), 0.9, now, "собака"),
                TagAssignment.Ai(OldCaption, TagName.From("cat"), 0.4, now),
                TagAssignment.UserAccepted(Photo.Id, TagName.From("grass"), accepted, now));
            db.TagRejections.Add(new TagRejection(Photo.Id, TagName.From("wolf"), accepted, now.AddHours(1)));
            db.Transcripts.Add(new Transcript(Video.Id, TranscriptRun.Id, TranscriptKind.Speech, "en", now));
            db.TranscriptSegments.AddRange(
                new TranscriptSegment(Video.Id, 0, TimeSpan.Zero, TimeSpan.FromSeconds(1.5), "Hello"),
                new TranscriptSegment(Video.Id, 1, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(3), "there"));
            db.Collections.AddRange(Trips, Summer, Cinema);
            db.CollectionMemberships.AddRange(
                new CollectionMembership(Summer.Id, Photo.Id, now, 1),
                new CollectionMembership(Summer.Id, ExcludedPhoto.Id, now, 2),
                new CollectionMembership(Cinema.Id, Video.Id, now, 1));
            db.SavedSearches.AddRange(Search, imageSearch);
            db.Embeddings.AddRange(
                Embedding.Create(Photo.Id, SearchModel, EmbeddingKind.Image, [1, 0, 0, 0], now),
                Embedding.Create(Photo.Id, OtherEmbeddingModel, EmbeddingKind.Image, [0, 1, 0, 0], now),
                Embedding.Create(Video.Id, SearchModel, EmbeddingKind.Image, [0, 0, 1, 0], now, keyframe0.Id),
                Embedding.Create(Video.Id, SearchModel, EmbeddingKind.Image, [0, 0, 0, 1], now, keyframe1.Id),
                Embedding.Create(ExcludedPhoto.Id, SearchModel, EmbeddingKind.Image, [1, 0, 0, 0], now));
            await db.SaveChangesAsync(token);
        }
    }
}
