using System.Collections.Concurrent;
using System.Xml.Linq;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Jobs;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.History;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Infrastructure.Abstractions.Sidecars;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.Files;
using MediaFileClassifier.Infrastructure.Media.Sidecars;
using MediaFileClassifier.Infrastructure.Tests.DataAccess;
using MediaFileClassifier.Testing.Files;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.UseCases.Activity.RecordActivity;
using MediaFileClassifier.UseCases.Libraries;
using MediaFileClassifier.UseCases.Metadata;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Metadata.History.RestoreFromHistory;
using MediaFileClassifier.UseCases.Metadata.UndoOperation;
using MediaFileClassifier.UseCases.Pairs;
using MediaFileClassifier.UseCases.Sidecars;
using MediaFileClassifier.UseCases.Sidecars.ChangeSidecarMode;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaFileClassifier.Infrastructure.Tests.Sidecars;

/// <summary>
/// A library with a real folder of files, and the synchronizer that writes their sidecars (E07-S10-T03).
/// </summary>
internal sealed class SidecarTestBed : IAsyncDisposable
{
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";

    private readonly TemporaryFolder disk;
    private readonly SwitchableSession session;
    private readonly RecordingSender sender = new();
    private readonly SidecarTiming timing;
    private readonly ForwardingPublisher publisher;

    private SidecarTestBed(TemporaryFolder disk, LibraryTestBed library, IndexedFolder folder, SidecarTiming timing)
    {
        this.disk = disk;
        this.timing = timing;
        LibraryBed = library;
        Folder = folder;
        session = new SwitchableSession(library.Library);
        publisher = new ForwardingPublisher(this);
        Writer = new HookedWriter(new XmpSidecarWriter(new SidecarLocator(), NullLogger<XmpSidecarWriter>.Instance));
        Synchronizer = CreateSynchronizer();
    }

    public LibraryTestBed LibraryBed { get; }

    public IOpenLibrary Library => LibraryBed.Library;

    public IndexedFolder Folder { get; }

    public string Root => Folder.PlatformHandle;

    public InMemorySettingsStore Settings { get; } = new() { IsLibraryOpen = true };

    public HookedWriter Writer { get; }

    public SidecarSynchronizer Synchronizer { get; private set; }

    public IReadOnlyList<RecordActivityCommand> Activities => [.. sender.Activities];

    public IReadOnlyList<SidecarsSynchronized> Reports => publisher.Of<SidecarsSynchronized>();

    public SidecarFolder State => Library.Library.Settings.GetSidecarFolder(Folder.Id);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static async Task<SidecarTestBed> CreateAsync(bool enabled = true, SidecarTiming? timing = null, int batchSize = 500)
    {
        var disk = new TemporaryFolder();
        var library = await LibraryTestBed.CreateAsync();
        var root = disk.Combine("media");
        Directory.CreateDirectory(root);
        var folder = IndexedFolder.Create(library.Library.Library.Id, root, root, LibraryTestBed.Start);
        await library.Library.Folders.AddAsync(folder, Token);
        var bed = new SidecarTestBed(disk, library, folder, timing ?? new SidecarTiming(TimeSpan.Zero, TimeSpan.Zero) { BatchSize = batchSize });
        if (enabled)
        {
            await library.Library.UpdateSettingsAsync(settings => settings with { SidecarsEnabled = true }, Token);
        }

        bed.Synchronizer.Start();
        if (timing is null)
        {
            await bed.Synchronizer.IdleAsync();
        }

        return bed;
    }

    public async Task<MediaItem> AddAsync(string relativePath) => (await AddAsync([relativePath]))[0];

    public async Task<IReadOnlyList<MediaItem>> AddAsync(IReadOnlyList<string> relativePaths)
    {
        var items = new List<MediaItem>();
        foreach (var path in relativePaths)
        {
            var file = PathOf(path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, "media " + path, Token);
            items.Add(MediaItem.Discover(
                Folder.Id, RelativePath.From(path), MediaType.Image, 10, LibraryTestBed.Start, LibraryTestBed.Start, (UInt128)path.GetHashCode(StringComparison.Ordinal), LibraryTestBed.Start));
        }

        await Library.Items.AddRangeAsync(items, Token);
        return items;
    }

    public async Task PairAsync(MediaItem raw, MediaItem shown)
    {
        await using var db = await new LibraryConnectionFactory(LibraryBed.Temporary.DatabasePath).CreateContextAsync(cancellationToken: Token);
        db.ItemPairs.Add(new ItemPair(raw.Id, shown.Id, LibraryTestBed.Start));
        await db.SaveChangesAsync(Token);
    }

    /// <summary>
    /// Pairs a RAW file with the picture next to it as the app does.
    /// </summary>
    public async Task PairAsAppAsync(MediaItem raw, MediaItem picture)
    {
        await Library.Items.ReplaceTechnicalMetadataAsync(new TechnicalMetadata { ItemId = raw.Id, ExtractedAt = LibraryTestBed.Start, ContainerFormat = RawPairing.RawFormat }, Token);
        await Library.Items.ReplaceTechnicalMetadataAsync(new TechnicalMetadata { ItemId = picture.Id, ExtractedAt = LibraryTestBed.Start, ContainerFormat = RawPairing.JpegFormat }, Token);
        using var updater = new ItemPairUpdater(publisher, LibraryBed.Clock);
        await updater.UpdateAsync(Library, [], Token);
        Assert.Equal(picture.Id, (await Library.Pairs.GetMainItemsAsync([raw.Id], Token))[raw.Id]);
        await Synchronizer.IdleAsync();
    }

    /// <summary>
    /// Renames a file outside the app, which then follows it.
    /// </summary>
    public async Task LosePictureAsync(MediaItem picture)
    {
        File.Delete(PathOf(picture.Path.Value));
        picture.ChangeStatus(MediaItemStatus.Missing, LibraryBed.Clock.Tick());
        await Library.Items.UpdateFilesAsync([picture], Token);
        using var updater = new ItemPairUpdater(publisher, LibraryBed.Clock);
        await updater.UpdateAsync(Library, [], Token);
        await Synchronizer.IdleAsync();
    }

    public async Task<MediaItem> AddInnerFolderAsync(string name, string file, SidecarMode mode)
    {
        var root = PathOf(name);
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, file), "media " + file, Token);
        var inner = IndexedFolder.Create(Library.Library.Id, root, root, LibraryTestBed.Start);
        await Library.Folders.AddAsync(inner, Token);
        await Library.UpdateSettingsAsync(settings => settings.With(new SidecarFolder(inner.Id, mode)), Token);
        var item = MediaItem.Discover(
            inner.Id, RelativePath.From(file), MediaType.Image, 10, LibraryTestBed.Start, LibraryTestBed.Start, (UInt128)file.GetHashCode(StringComparison.Ordinal), LibraryTestBed.Start);
        await Library.Items.AddRangeAsync([item], Token);
        return item;
    }

    public async Task MergeInnerFolderAsync(MediaItem item, string name)
    {
        var inner = (await Library.Folders.GetAsync(item.FolderId, Token))!;
        await new FolderMerging(NullLogger.Instance, null, null, publisher).MergeAsync(Library, Folder, inner, name, Token);
    }

    public Task NeedAsync(MediaItem item) => ((IPublisher)publisher).Publish(new SidecarsNeeded([item.Id, item.Id]), Token);

    public async Task MoveAsync(MediaItem item, string to)
    {
        File.Move(PathOf(item.Path.Value), PathOf(to));
        item.Relocate(Folder.Id, RelativePath.From(to));
        await Library.Items.UpdateFilesAsync([item], Token);
        await ((IPublisher)publisher).Publish(new SidecarsNeeded([item.Id]), Token);
        await Synchronizer.IdleAsync();
    }

    /// <summary>
    /// Edits items as the app does, with the notification, and doesn't wait for the sidecars.
    /// </summary>
    public async Task ImportAsync(MediaItem item, ISidecarReader? reader = null)
    {
        var importer = new SidecarImporter(
            publisher,
            LibraryBed.Clock,
            NullLogger<SidecarImporter>.Instance,
            reader ?? new XmpSidecarReader(new SidecarLocator(), NullLogger<XmpSidecarReader>.Instance),
            TimeSpan.Zero);
        await importer.ImportAsync(Library, item, Folder, Token);
        await Synchronizer.IdleAsync();
    }

    /// <summary>
    /// Writes a sidecar as another tool would.
    /// </summary>
    /// <param name="relativePath">The sidecar's path.</param>
    /// <param name="keywords">Its keywords.</param>
    /// <param name="title">Its title, or null for none.</param>
    /// <param name="description">Its description, or null for none.</param>
    public void WriteSidecar(string relativePath, IEnumerable<string> keywords, string? title = null, string? description = null) =>
        File.WriteAllText(PathOf(relativePath), TestSidecar.Create(keywords, title, description));

    /// <summary>
    /// Gets the item's user tags.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>The tags in ordinal order.</returns>
    public async Task<IReadOnlyList<string>> UserTagsAsync(MediaItem item) =>
        [.. (await Library.Metadata.GetAsync(item.Id, Token)).Tags.Where(tag => tag.Source == MetadataSource.User).Select(tag => tag.Tag.Value).Order(StringComparer.Ordinal)];

    public Task EditAsync(IReadOnlyList<MediaItem> items, params MetadataEdit[] edits) =>
        new EditMetadataCommandHandler(session, LibraryBed.Clock, publisher)
            .Handle(new EditMetadataCommand([.. items.Select(item => item.Id)], edits), Token);

    /// <summary>
    /// Edits an item after <see cref="CloseAsync"/>, as if the app closed before the sidecar was written.
    /// </summary>
    public Task EditWhileClosedAsync(MediaItem item, params MetadataEdit[] edits) =>
        new EditMetadataCommandHandler(new SwitchableSession(Library), LibraryBed.Clock, new FakePublisher())
            .Handle(new EditMetadataCommand([item.Id], edits), Token);

    public async Task EditAndWriteAsync(MediaItem item, params MetadataEdit[] edits)
    {
        await EditAsync([item], edits);
        await Synchronizer.IdleAsync();
    }

    /// <summary>
    /// Restores everything an item had before its newest history entry, and gives the restore's own operation.
    /// </summary>
    public async Task<Id<MetadataOperation>> RestoreAsync(MediaItem item)
    {
        var newest = (await Library.MetadataHistory.GetItemHistoryAsync(item.Id, null, 1, Token)).Entries[0].Operation.OperationId;
        var result = await new RestoreFromHistoryHandlers(session, publisher).Handle(new RestoreFromHistoryCommand(item.Id, newest, HistoryRestoreTarget.All), Token);
        await Synchronizer.IdleAsync();
        return result!.OperationId;
    }

    public async Task UndoAsync(Id<MetadataOperation> operation)
    {
        await new UndoMetadataOperationCommandHandler(session, publisher).Handle(new UndoMetadataOperationCommand(operation), Token);
        await Synchronizer.IdleAsync();
    }

    /// <summary>
    /// Stores the result of an analyzer, with the notification the analysis publishes.
    /// </summary>
    public async Task AnalyzeAsync(MediaItem item, string tag, Id<ProcessingJob>? job = null, string analyzer = AnalyzerKeys.Describer, bool notifies = true)
    {
        var run = AnalysisRun.Start(item.Id, analyzer, LibraryBed.Model, null, LibraryBed.Clock.Tick());
        run.Complete(LibraryBed.Clock.Tick());
        var now = LibraryBed.Clock.GetUtcNow();
        await Library.AnalyzerStates.ApplyRunAsync(
            run, [], [TagAssignment.Ai(run, TagName.From(tag), 0.5, now)], 1, AnalyzerState.Done(item.Id, analyzer, run.Id, now), job, Token);
        if (notifies)
        {
            await ((IPublisher)publisher).Publish(new ItemsMetadataChanged([item.Id], ItemMetadataChange.Analysis), Token);
        }
    }

    public async Task SetEnabledAsync(bool enabled)
    {
        await Library.UpdateSettingsAsync(settings => settings with { SidecarsEnabled = enabled }, Token);
        Settings.SetValue(KnownSettings.SidecarsEnabled, enabled);
        await Synchronizer.IdleAsync();
    }

    public async Task<bool> SetModeAsync(SidecarMode mode)
    {
        var found = await new ChangeSidecarModeCommandHandler(session, Synchronizer).Handle(new ChangeSidecarModeCommand(Folder.Id, mode), Token);
        await Synchronizer.IdleAsync();
        return found;
    }

    /// <summary>
    /// Closes the library as the app does when it quits.
    /// </summary>
    public async Task CloseAsync()
    {
        session.Switch(null);
        Synchronizer.Dispose();
        await Synchronizer.IdleAsync();
    }

    public async Task RestartAsync(Func<Task>? beforeStart = null)
    {
        await CloseAsync();
        await LibraryBed.ReopenAsync();
        if (beforeStart is not null)
        {
            await beforeStart();
        }

        session.Switch(Library);
        Synchronizer = CreateSynchronizer();
        Synchronizer.Start();
        await Synchronizer.IdleAsync();
    }

    public string PathOf(string relativePath) => Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));

    public bool HasSidecar(string relativePath) => File.Exists(PathOf(relativePath) + ".xmp");

    public IReadOnlyList<string> TagsOf(string relativePath) =>
        [.. XDocument.Load(PathOf(relativePath) + ".xmp").Descendants(Dc + "subject").Descendants(Rdf + "li").Select(tag => tag.Value).Order(StringComparer.Ordinal)];

    public string? TitleOf(string relativePath) =>
        XDocument.Load(PathOf(relativePath) + ".xmp").Descendants(Dc + "title").Descendants(Rdf + "li").SingleOrDefault()?.Value;

    public async ValueTask DisposeAsync()
    {
        Writer.Before = null;
        await CloseAsync();
        await LibraryBed.DisposeAsync();
        disk.Dispose();
    }

    private SidecarSynchronizer CreateSynchronizer()
    {
        var writer = new SidecarFolderWriter(
            LibraryBed.Clock, NullLogger<SidecarFolderWriter>.Instance, Writer, new FileSystemMediaFileSource(), TimeSpan.Zero);
        return new SidecarSynchronizer(session, writer, sender, publisher, LibraryBed.Clock, NullLogger<SidecarSynchronizer>.Instance, Settings, timing);
    }

    /// <summary>
    /// The real writer, with a hook before each write that can hold it or replace its result.
    /// </summary>
    internal sealed class HookedWriter(ISidecarWriter inner) : ISidecarWriter
    {
        private readonly ConcurrentQueue<string> paths = new();

        public Func<string, Task<SidecarWriteResult?>>? Before { get; set; }

        public int Writes => paths.Count;

        public IReadOnlyList<string> Paths => [.. paths];

        public async Task<SidecarWriteResult> WriteAsync(string mediaPath, SidecarUpdate update, CancellationToken cancellationToken)
        {
            paths.Enqueue(mediaPath);
            return Before is { } before && await before(mediaPath).WaitAsync(cancellationToken) is { } result
                ? result
                : await inner.WriteAsync(mediaPath, update, cancellationToken);
        }
    }

    private sealed class SwitchableSession(IOpenLibrary? current) : ILibrarySession
    {
        public event EventHandler? CurrentChanged;

        public IOpenLibrary? Current { get; private set; } = current;

        public void Switch(IOpenLibrary? library)
        {
            Current = library;
            CurrentChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task SetCurrentAsync(IOpenLibrary? library) => throw new NotSupportedException();
    }

    private sealed class RecordingSender : FakeSender
    {
        public ConcurrentQueue<RecordActivityCommand> Activities { get; } = new();

        protected override object? Handle(object request)
        {
            Activities.Enqueue((RecordActivityCommand)request);
            return null;
        }
    }

    private sealed class ForwardingPublisher(SidecarTestBed bed) : FakePublisher, IPublisher
    {
        async Task IPublisher.Publish<TNotification>(TNotification notification, CancellationToken cancellationToken)
        {
            await Publish(notification, cancellationToken);
            var handler = new SidecarChangeHandler(bed.Synchronizer);
            await (notification switch
            {
                ItemsMetadataChanged changed => handler.Handle(changed, cancellationToken),
                SidecarsNeeded needed => handler.Handle(needed, cancellationToken),
                _ => Task.CompletedTask,
            });
        }
    }
}
