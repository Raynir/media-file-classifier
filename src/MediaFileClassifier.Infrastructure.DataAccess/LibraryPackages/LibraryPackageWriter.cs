using System.Globalization;
using System.Reflection;
using System.Text.Json;
using MediaFileClassifier.Domain.Analysis;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Search.Filters;
using MediaFileClassifier.Infrastructure.DataAccess.CustomFields;
using MediaFileClassifier.Infrastructure.DataAccess.Database;
using MediaFileClassifier.Infrastructure.DataAccess.Database.Conversions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using T = MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages.LibraryPackageFormat.Tables;

namespace MediaFileClassifier.Infrastructure.DataAccess.LibraryPackages;

/// <summary>
/// Writes a library package (E07-S08-T01, D074). Everything is read from one read transaction, so the package is a
/// consistent snapshot even while jobs write to the library (user's choice, 2026-12-20). Items are written in pages
/// with all their data, which keeps memory flat and gives progress per item. The package is built in a hidden temp
/// file next to the destination, in one transaction with deferred foreign keys, vacuumed, and only then renamed onto
/// the destination.
/// </summary>
/// <param name="connections">The library's connections.</param>
/// <param name="clock">The export time.</param>
internal sealed class LibraryPackageWriter(LibraryConnectionFactory connections, TimeProvider clock) : ILibraryPackageWriter
{
    /// <summary>
    /// Items read and written at a time.
    /// </summary>
    internal const int PageSize = 500;

    /// <inheritdoc />
    public Task<LibraryPackageResult> WriteAsync(
        LibraryPackageOptions options,
        string destinationPath,
        IProgress<LibraryPackageProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        Validate(options);

        var destination = Path.GetFullPath(destinationPath);
        var folder = Path.GetDirectoryName(destination) ?? throw new ArgumentException("The destination has no folder.", nameof(destinationPath));
        if (!Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException($"The destination folder doesn't exist: {folder}");
        }

        // SQLite runs synchronously; keep the caller's thread free.
        return Task.Run(() => WriteFileAsync(options, destination, folder, progress, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Gets the hidden temp file a package is built in, next to its destination.
    /// </summary>
    /// <param name="destination">The destination's full path.</param>
    /// <param name="id">Distinguishes concurrent exports.</param>
    /// <returns>The temp file's full path.</returns>
    internal static string TempPath(string destination, Guid id) =>
        Path.Combine(Path.GetDirectoryName(destination)!, $".{Path.GetFileName(destination)}.{id:N}.tmp");

    /// <summary>
    /// Gets a folder's machine-independent label: the last segment of its display path, the volume label or drive
    /// letter for a drive root (E01-S09 gap G2).
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <returns>The label.</returns>
    internal static string Label(IndexedFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);

        var segments = folder.DisplayPath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        var last = segments.Length == 0 ? string.Empty : segments[^1];
        if (segments.Length <= 1 && last.EndsWith(':'))
        {
            // A drive root such as D:\ has no name of its own.
            return string.IsNullOrWhiteSpace(folder.VolumeLabel) ? last.TrimEnd(':') : folder.VolumeLabel;
        }

        return last.Length == 0 ? "Folder" : last;
    }

    private static void Validate(LibraryPackageOptions options)
    {
        if (options.Scope == PackageScope.Folders && options.FolderIds is not { Count: > 0 })
        {
            throw new ArgumentException("A folders export needs at least one folder.", nameof(options));
        }

        if (options.Scope == PackageScope.Selection && options.ItemIds is not { Count: > 0 })
        {
            throw new ArgumentException("A selection export needs at least one item.", nameof(options));
        }
    }

    private static void DeleteStaleTemps(string folder, string destination)
    {
        // Left by an export that crashed (with its rollback journal); only this destination's own temp files, by their exact pattern.
        var prefix = $".{Path.GetFileName(destination)}.";
        foreach (var file in Directory.EnumerateFiles(folder, prefix + "*.tmp"))
        {
            var id = Path.GetFileName(file)[prefix.Length..^".tmp".Length];
            if (id.Length == 32 && Guid.TryParseExact(id, "N", out _))
            {
                TryDelete(file);
                TryDelete(file + "-journal");
            }
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still in use (another export to the same file), or not ours to delete: leave it.
        }
    }

    private static string AppVersion()
    {
        var version = typeof(LibraryPackageWriter).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? version : version[..plus];
    }

    private async Task<LibraryPackageResult> WriteFileAsync(
        LibraryPackageOptions options,
        string destination,
        string folder,
        IProgress<LibraryPackageProgress>? progress,
        CancellationToken cancellationToken)
    {
        DeleteStaleTemps(folder, destination);
        var packageId = Guid.CreateVersion7(clock.GetUtcNow());
        var temp = TempPath(destination, packageId);
        try
        {
            var (itemCount, models) = await FillAsync(options, temp, packageId, progress, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temp, destination, overwrite: true);
            return new LibraryPackageResult(packageId, itemCount, models, new FileInfo(destination).Length);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
        finally
        {
            // An export still running when the library closed returns its connection to the pool afterwards.
            if (connections.IsClosed)
            {
                connections.Close();
            }
        }
    }

    private async Task<(int ItemCount, IReadOnlyList<Id<ModelRegistration>> Models)> FillAsync(
        LibraryPackageOptions options,
        string temp,
        Guid packageId,
        IProgress<LibraryPackageProgress>? progress,
        CancellationToken cancellationToken)
    {
        await using var db = await connections.CreateContextAsync(cancellationToken: cancellationToken).ConfigureAwait(false);

        // One snapshot for the whole export: SQLite's deferred transaction pins it at the first read.
        await using var snapshot = await db.BeginSnapshotAsync(cancellationToken).ConfigureAwait(false);

        var package = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = temp,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false, // A pooled connection would keep the file open, and the rename would fail.
        }.ToString());
        await using (package.ConfigureAwait(false))
        {
            package.Open();
            Execute(package, null, string.Create(CultureInfo.InvariantCulture, $"PRAGMA application_id = {LibraryPackageFormat.ApplicationId}; PRAGMA journal_mode = DELETE; PRAGMA foreign_keys = OFF;"));
            int itemCount;
            IReadOnlyList<Id<ModelRegistration>> models;
            using (var transaction = package.BeginTransaction())
            {
                Execute(package, transaction, PackageSchema.Create);

                // Rows go in item by item, library-level rows at the end, so the keys aren't enforced while they go in:
                // with deferred keys SQLite looks for child rows on every parent insert, and a scan of the child tables
                // without an index on the key made the export grow with the square of the items (MFC-1190). The keys are
                // checked once before the commit instead.
                var export = new Export(db, package, transaction, options);
                (itemCount, models) = await export.RunAsync(packageId, clock.GetUtcNow(), AppVersion(), progress, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                CheckKeys(package, transaction);
                transaction.Commit();
            }

            // Not cancellable once started, and quick next to the export itself.
            Execute(package, null, "VACUUM;");
            package.Close();
            return (itemCount, models);
        }
    }

    /// <summary>
    /// Checks that every foreign key of the written rows points at a row that was written.
    /// </summary>
    /// <param name="package">The package file.</param>
    /// <param name="transaction">The transaction that writes it.</param>
    /// <exception cref="InvalidOperationException">A row points at a row that isn't there.</exception>
    internal static void CheckKeys(SqliteConnection package, SqliteTransaction transaction)
    {
        using var command = package.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA foreign_key_check;";
        using var reader = command.ExecuteReader();
        if (reader.Read())
        {
            // Columns: the table of the row, its rowid, the table it points at, and the key's number.
            throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture,
                $"The package has a row in {reader.GetString(0)} that points at a missing row of {reader.GetString(2)}."));
        }
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // Constant SQL of this assembly.
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// One export's state: the open tables and what the written rows refer to.
    /// </summary>
    private sealed class Export(LibraryDbContext db, SqliteConnection package, SqliteTransaction transaction, LibraryPackageOptions options)
    {
        private readonly HashSet<Id<MediaItem>> items = [];
        private readonly HashSet<Id<IndexedFolder>> folders = [];
        private readonly HashSet<Id<ModelRegistration>> models = [];
        private readonly HashSet<Id<ModelRegistration>> embeddingModels = [];
        private readonly HashSet<Id<Collection>> collections = [];
        private readonly HashSet<Id<CustomField>> usedCustomFields = [];

        public async Task<(int ItemCount, IReadOnlyList<Id<ModelRegistration>> Models)> RunAsync(
            Guid packageId,
            DateTimeOffset now,
            string appVersion,
            IProgress<LibraryPackageProgress>? progress,
            CancellationToken cancellationToken)
        {
            var library = await db.Libraries.SingleAsync(cancellationToken).ConfigureAwait(false);
            var itemIds = await FindItemsAsync(cancellationToken).ConfigureAwait(false);
            var wantedModels = await FindEmbeddingModelsAsync(library, cancellationToken).ConfigureAwait(false);

            progress?.Report(new LibraryPackageProgress(0, itemIds.Count));
            using (var tables = new ItemTables(package, transaction))
            {
                for (var start = 0; start < itemIds.Count; start += PageSize)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var page = itemIds.GetRange(start, Math.Min(PageSize, itemIds.Count - start));
                    await WritePageAsync(tables, page, wantedModels, cancellationToken).ConfigureAwait(false);
                    progress?.Report(new LibraryPackageProgress(start + page.Count, itemIds.Count));
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            await WriteFoldersAsync(cancellationToken).ConfigureAwait(false);
            await WriteCollectionsAsync(cancellationToken).ConfigureAwait(false);
            await WriteSavedSearchesAsync(cancellationToken).ConfigureAwait(false);
            await WriteCustomFieldsAsync(cancellationToken).ConfigureAwait(false);

            if (library.Settings.ActiveSearchModelId is { } active)
            {
                models.Add(active);
            }

            var writtenModels = await WriteModelsAsync(cancellationToken).ConfigureAwait(false);
            using (var row = new PackageTable(package, transaction, T.Library, "id", "name", "active_search_model_id"))
            {
                var searchModel = library.Settings.ActiveSearchModelId;
                row.Insert(PackageEncoding.Id(library.Id), library.Name, searchModel is { } id && writtenModels.Contains(id) ? PackageEncoding.Id(id) : null);
            }

            var included = embeddingModels.OrderBy(id => id.Value).ToList();
            WriteManifest(packageId, now, appVersion, library, itemIds.Count, included);
            return (itemIds.Count, included);
        }

        private async Task<List<Id<MediaItem>>> FindItemsAsync(CancellationToken cancellationToken)
        {
            // Items the user excluded never travel (E02-S10); every other status does (user's choice, 2026-12-20).
            var live = db.MediaItems.Where(item => item.Status != MediaItemStatus.Excluded);
            switch (options.Scope)
            {
                case PackageScope.Library:
                    return await live.Select(item => item.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
                case PackageScope.Folders:
                    var chosen = options.FolderIds!.Distinct().ToList();
                    return await live.Where(item => chosen.Contains(item.FolderId)).Select(item => item.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
                default:
                    var found = new List<Id<MediaItem>>();
                    foreach (var chunk in options.ItemIds!.Distinct().Chunk(PageSize))
                    {
                        // With the RAW files hidden behind the selected pictures: every file has its own row.
                        found.AddRange(await live.Where(item => chunk.Contains(item.Id) || db.ItemPairs.Any(pair => pair.ItemId == item.Id && chunk.Contains(pair.MainItemId))).Select(item => item.Id).ToListAsync(cancellationToken).ConfigureAwait(false));
                    }

                    return [.. found.Distinct()];
            }
        }

        private async Task<HashSet<Id<ModelRegistration>>> FindEmbeddingModelsAsync(Library library, CancellationToken cancellationToken) => options.Embeddings switch
        {
            PackageEmbeddings.None => [],
            PackageEmbeddings.ActiveModel => library.Settings.ActiveSearchModelId is { } active ? [active] : await OnlyEmbeddingModelAsync(cancellationToken).ConfigureAwait(false),
            _ => [.. await db.Embeddings.Select(embedding => embedding.ModelId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false)],
        };

        // With no active search model set, the only model that has embeddings counts as the active one (user's choice, 2026-12-21).
        private async Task<HashSet<Id<ModelRegistration>>> OnlyEmbeddingModelAsync(CancellationToken cancellationToken)
        {
            var found = await db.Embeddings.Select(embedding => embedding.ModelId).Distinct().Take(2).ToListAsync(cancellationToken).ConfigureAwait(false);
            return found.Count == 1 ? [found[0]] : [];
        }

        private async Task WritePageAsync(ItemTables tables, List<Id<MediaItem>> page, HashSet<Id<ModelRegistration>> wantedModels, CancellationToken cancellationToken)
        {
            foreach (var item in await db.MediaItems.Where(item => page.Contains(item.Id)).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                items.Add(item.Id);
                folders.Add(item.FolderId);
                tables.Items.Insert(
                    PackageEncoding.Id(item.Id),
                    PackageEncoding.Id(item.FolderId),
                    item.Path.Value,
                    PackageEncoding.Name<MediaType>(item.MediaType),
                    item.SizeBytes,
                    PackageEncoding.Time(item.FileCreatedAt),
                    PackageEncoding.Time(item.FileModifiedAt),
                    PackageEncoding.Time(item.ImportedAt),
                    PackageEncoding.Hash(item.Hashes.Fingerprint),
                    PackageEncoding.Hash(item.Hashes.ContentHash),
                    PackageEncoding.Hash(item.Hashes.PerceptualHash),
                    PackageEncoding.Name<ReviewStatus>(item.ReviewStatus),
                    PackageEncoding.Time(item.ReviewStatusChangedAt),
                    PackageEncoding.Name(item.ReviewOutcome),
                    PackageEncoding.Flag(item.IsFavorite),
                    PackageEncoding.Time(item.FavoriteChangedAt),
                    PackageEncoding.Name<MediaItemStatus>(item.Status));
            }

            foreach (var metadata in await db.TechnicalMetadata.Where(metadata => page.Contains(metadata.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                tables.TechnicalMetadata.Insert(
                    PackageEncoding.Id(metadata.ItemId),
                    metadata.Width,
                    metadata.Height,
                    PackageEncoding.Name<ImageOrientation>(metadata.Orientation),
                    PackageEncoding.Milliseconds(metadata.Duration),
                    metadata.FrameCount,
                    metadata.LoopCount,
                    metadata.FrameRate,
                    metadata.ContainerFormat,
                    metadata.MimeType,
                    metadata.VideoCodec,
                    metadata.AudioCodec,
                    PackageEncoding.Flag(metadata.HasAudio),
                    metadata.ColorSpace,
                    metadata.BitRate,
                    PackageEncoding.WallClock(metadata.DateTaken),
                    metadata.DateTakenOffset is { } offset ? (long)offset.TotalMinutes : null,
                    PackageEncoding.Name(metadata.DateTakenSource),
                    metadata.CameraMake,
                    metadata.CameraModel,
                    metadata.LensModel,
                    metadata.Location?.Latitude,
                    metadata.Location?.Longitude,
                    metadata.Location?.AltitudeMeters,
                    RawMetadataScrubber.Scrub(metadata.RawMetadataJson),
                    PackageEncoding.Warnings(metadata.Warnings),
                    PackageEncoding.Time(metadata.ExtractedAt));
            }

            foreach (var value in await db.TechnicalFieldValues.Where(value => page.Contains(value.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                tables.TechnicalFieldValues.Insert(
                    PackageEncoding.Id(value.ItemId),
                    PackageEncoding.Name<DescriptiveField>(value.Field),
                    PackageEncoding.Value(value.Value),
                    PackageEncoding.Flag(value.Value.IsList),
                    value.Value.OtherForm,
                    PackageEncoding.Time(value.ReadAt));
            }

            var keyframes = new HashSet<Id<Keyframe>>();
            foreach (var keyframe in await db.Keyframes.Where(keyframe => page.Contains(keyframe.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                keyframes.Add(keyframe.Id);
                tables.Keyframes.Insert(
                    PackageEncoding.Id(keyframe.Id),
                    PackageEncoding.Id(keyframe.ItemId),
                    keyframe.Index,
                    PackageEncoding.Milliseconds(keyframe.Timestamp),
                    keyframe.FrameNumber,
                    PackageEncoding.Hash(keyframe.PerceptualHash));
            }

            // Only each analyzer's active, completed and applied run (D074); previous and staged runs stay home.
            var runs = new HashSet<Id<AnalysisRun>>();
            var activeRuns = await db.AnalysisRuns
                .Where(run => page.Contains(run.ItemId) && run.IsActive && !run.IsStaged && run.Status == AnalysisRunStatus.Completed)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var run in activeRuns.Where(run => run.CompletedAt is not null))
            {
                runs.Add(run.Id);
                models.Add(run.ModelId);
                tables.AnalysisRuns.Insert(
                    PackageEncoding.Id(run.Id),
                    PackageEncoding.Id(run.ItemId),
                    run.Analyzer,
                    run.ProviderId,
                    PackageEncoding.Id(run.ModelId),
                    run.ModelVersion,
                    run.PromptVersion,
                    PackageEncoding.Time(run.StartedAt),
                    PackageEncoding.Time(run.CompletedAt),
                    PackageEncoding.Time(run.RejectedAt));
            }

            var runList = runs.ToList();
            foreach (var value in await db.AiFieldValues.Where(value => runList.Contains(value.RunId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                models.Add(value.ModelId);
                tables.AiFieldValues.Insert(
                    PackageEncoding.Id(value.RunId),
                    PackageEncoding.Id(value.ItemId),
                    PackageEncoding.Name<DescriptiveField>(value.Field),
                    PackageEncoding.Value(value.Value),
                    PackageEncoding.Flag(value.Value.IsList),
                    value.Value.OtherForm,
                    PackageEncoding.Id(value.ModelId),
                    value.Confidence,
                    PackageEncoding.Time(value.CreatedAt));
            }

            foreach (var value in await db.UserFieldValues.Where(value => page.Contains(value.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                tables.UserFieldValues.Insert(
                    PackageEncoding.Id(value.ItemId),
                    PackageEncoding.Name<DescriptiveField>(value.Field),
                    PackageEncoding.Value(value.Value),
                    PackageEncoding.Flag(value.Value.IsList),
                    value.Value.OtherForm,
                    PackageEncoding.Name<UserValueOrigin>(value.Origin),
                    PackageEncoding.Run(value.AcceptedFrom),
                    value.SuggestionRunId is { } suggestion && runs.Contains(suggestion) ? PackageEncoding.Id(suggestion) : null,
                    PackageEncoding.Time(value.UpdatedAt));
            }

            foreach (var (itemId, entry) in (await CustomValueStore.LoadAsync(db, page, cancellationToken).ConfigureAwait(false))
                .SelectMany(item => item.Select(entry => (item.Key, entry))))
            {
                tables.CustomFieldValues.Insert(
                    PackageEncoding.Id(itemId),
                    PackageEncoding.Id(entry.FieldId),
                    PackageEncoding.CustomValue(entry.Value),
                    PackageEncoding.Id(entry.Value.ChoiceId),
                    PackageEncoding.Time(entry.UpdatedAt));
                usedCustomFields.Add(entry.FieldId);
            }

            // Technical and user tags, and the AI tags of the included runs.
            var tags = await db.TagAssignments.Where(tag => page.Contains(tag.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var tag in tags.Where(tag => tag.RunId is not { } run || runs.Contains(run)))
            {
                if (tag.ModelId is { } model)
                {
                    models.Add(model);
                }

                tables.TagAssignments.Insert(
                    PackageEncoding.Id(tag.ItemId),
                    tag.Tag.Value,
                    PackageEncoding.Name<MetadataSource>(tag.Source),
                    PackageEncoding.Id(tag.RunId),
                    PackageEncoding.Id(tag.ModelId),
                    tag.Confidence,
                    PackageEncoding.Name(tag.Origin),
                    PackageEncoding.Run(tag.AcceptedFrom),
                    tag.OtherForm,
                    PackageEncoding.Flag(tag.IsOtherFormDerived),
                    PackageEncoding.Time(tag.CreatedAt));
            }

            foreach (var rejection in await db.TagRejections.Where(rejection => page.Contains(rejection.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                tables.TagRejections.Insert(
                    PackageEncoding.Id(rejection.ItemId),
                    rejection.Tag.Value,
                    PackageEncoding.Run(rejection.RejectedFrom),
                    PackageEncoding.Time(rejection.RejectedAt));
            }

            // A transcript belongs to its run: it goes when the run does.
            var transcripts = (await db.Transcripts.Where(transcript => page.Contains(transcript.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false))
                .Where(transcript => runs.Contains(transcript.RunId))
                .ToList();
            foreach (var transcript in transcripts)
            {
                tables.Transcripts.Insert(
                    PackageEncoding.Id(transcript.ItemId),
                    PackageEncoding.Id(transcript.RunId),
                    PackageEncoding.Name(transcript.Kind),
                    transcript.Language,
                    PackageEncoding.Time(transcript.CreatedAt));
            }

            var transcribed = transcripts.Select(transcript => transcript.ItemId).ToList();
            if (transcribed.Count > 0)
            {
                foreach (var segment in await db.TranscriptSegments.Where(segment => transcribed.Contains(segment.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false))
                {
                    tables.TranscriptSegments.Insert(
                        PackageEncoding.Id(segment.ItemId),
                        segment.SegmentIndex,
                        PackageEncoding.Milliseconds(segment.Start),
                        PackageEncoding.Milliseconds(segment.End),
                        segment.Text);
                }
            }

            foreach (var membership in await db.CollectionMemberships.Where(membership => page.Contains(membership.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                collections.Add(membership.CollectionId);
                tables.CollectionMemberships.Insert(
                    PackageEncoding.Id(membership.CollectionId),
                    PackageEncoding.Id(membership.ItemId),
                    PackageEncoding.Time(membership.AddedAt),
                    membership.Position);
            }

            if (wantedModels.Count > 0)
            {
                var wanted = wantedModels.ToList();
                var embeddings = await db.Embeddings
                    .Where(embedding => page.Contains(embedding.ItemId) && wanted.Contains(embedding.ModelId))
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var embedding in embeddings.Where(embedding => embedding.KeyframeId is not { } keyframe || keyframes.Contains(keyframe)))
                {
                    models.Add(embedding.ModelId);
                    embeddingModels.Add(embedding.ModelId);
                    tables.Embeddings.Insert(
                        PackageEncoding.Id(embedding.Id),
                        PackageEncoding.Id(embedding.ItemId),
                        PackageEncoding.Id(embedding.ModelId),
                        PackageEncoding.Name(embedding.Kind),
                        PackageEncoding.Id(embedding.KeyframeId),
                        embedding.Dimension,
                        HalfVectorConverter.ToBytes(embedding.Vector),
                        PackageEncoding.Time(embedding.CreatedAt));
                }
            }
        }

        private async Task WriteFoldersAsync(CancellationToken cancellationToken)
        {
            var all = await db.Folders.ToListAsync(cancellationToken).ConfigureAwait(false);
            var chosen = options.Scope switch
            {
                PackageScope.Library => all,
                PackageScope.Folders => [.. all.Where(folder => options.FolderIds!.Contains(folder.Id) || folders.Contains(folder.Id))],
                _ => [.. all.Where(folder => folders.Contains(folder.Id))],
            };

            using var table = new PackageTable(
                package,
                transaction,
                T.Folders,
                "id",
                "label",
                "include_subfolders",
                "include_patterns",
                "exclude_patterns",
                "include_hidden",
                "include_cloud_placeholders",
                "selected_files_only",
                "added_at");
            foreach (var folder in chosen)
            {
                table.Insert(
                    PackageEncoding.Id(folder.Id),
                    Label(folder),
                    PackageEncoding.Flag(folder.Rules.IncludeSubfolders),
                    PackageEncoding.List(folder.Rules.IncludePatterns),
                    PackageEncoding.List(folder.Rules.ExcludePatterns),
                    PackageEncoding.Flag(folder.Rules.IncludeHidden),
                    PackageEncoding.Flag(folder.Rules.IncludeCloudPlaceholders),
                    PackageEncoding.Flag(folder.SelectedFilesOnly),
                    PackageEncoding.Time(folder.AddedAt));
            }
        }

        private async Task WriteCollectionsAsync(CancellationToken cancellationToken)
        {
            var all = await db.Collections.ToListAsync(cancellationToken).ConfigureAwait(false);
            var byId = all.ToDictionary(collection => collection.Id);
            HashSet<Id<Collection>> chosen;
            if (options.Scope == PackageScope.Library)
            {
                chosen = [.. byId.Keys];
            }
            else
            {
                // The collections the items are in, and their parents up to the top, so the tree stays whole.
                chosen = [];
                foreach (var id in collections)
                {
                    for (Id<Collection>? current = id; current is { } next && byId.TryGetValue(next, out var collection) && chosen.Add(next);)
                    {
                        current = collection.ParentId;
                    }
                }
            }

            using var table = new PackageTable(package, transaction, T.Collections, "id", "name", "parent_id", "created_at", "cover_item_id", "include_sub_collections");
            foreach (var collection in all.Where(collection => chosen.Contains(collection.Id)))
            {
                // The cover file is a local picture, never exported (user's choice, 2026-12-20); a cover item only when it's in the package.
                table.Insert(
                    PackageEncoding.Id(collection.Id),
                    collection.Name,
                    PackageEncoding.Id(collection.ParentId),
                    PackageEncoding.Time(collection.CreatedAt),
                    collection.CoverItemId is { } cover && items.Contains(cover) ? PackageEncoding.Id(cover) : null,
                    PackageEncoding.Flag(collection.IncludeSubCollections));
            }
        }

        private async Task WriteSavedSearchesAsync(CancellationToken cancellationToken)
        {
            // Every saved search, in every scope (user's choice, 2026-12-20): they're library-level and refer to nothing by key.
            using var table = new PackageTable(
                package,
                transaction,
                T.SavedSearches,
                "id",
                "name",
                "kind",
                "query_text",
                "filters_json",
                "sort",
                "sort_descending",
                "sort_field_id",
                "similar_item_ids",
                "similar_name",
                "image_name",
                "image_embedding",
                "image_model_id",
                "image_copy",
                "created_at",
                "updated_at");
            foreach (var search in await db.SavedSearches.ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                var query = search.Query;
                if (query.ImageModelId is { } model)
                {
                    models.Add(model);
                }

                // Its fields go along even if no included item has a value, or the import would lose the order or a filter.
                if (query.SortFieldId is { } sortField)
                {
                    usedCustomFields.Add(sortField);
                }

                usedCustomFields.UnionWith(CustomFieldFilterId.FieldsOf(query.FiltersJson));

                table.Insert(
                    PackageEncoding.Id(search.Id),
                    search.Name,
                    PackageEncoding.Name(query.Kind),
                    query.Text,
                    query.FiltersJson,
                    PackageEncoding.Name(query.Sort),
                    PackageEncoding.Flag(query.SortDescending),
                    PackageEncoding.Id(query.SortFieldId),
                    PackageEncoding.IdList(query.SimilarItemIds),
                    query.SimilarName,
                    RawMetadataScrubber.ContainsAbsolutePath(query.ImageName) ? Path.GetFileName(query.ImageName!.Replace('\\', '/')) : query.ImageName,
                    query.ImageEmbedding is { } vector ? HalfVectorConverter.ToBytes(vector) : null,
                    PackageEncoding.Id(query.ImageModelId),
                    query.ImageCopy?.ToArray(),
                    PackageEncoding.Time(search.CreatedAt),
                    PackageEncoding.Time(search.UpdatedAt));
            }
        }

        // Every field of a whole library, otherwise those with a value on an included item or that a saved search sorts or filters by; each with all its choices.
        private async Task WriteCustomFieldsAsync(CancellationToken cancellationToken)
        {
            var all = await db.CustomFields.Where(field => field.DeletedAt == null).OrderBy(field => field.Position).ToListAsync(cancellationToken).ConfigureAwait(false);
            var chosen = all.FindAll(field => options.Scope == PackageScope.Library || usedCustomFields.Contains(field.Id));
            using (var table = new PackageTable(package, transaction, T.CustomFields, "id", "name", "type", "unit", "position", "created_at"))
            {
                foreach (var field in chosen)
                {
                    table.Insert(
                        PackageEncoding.Id(field.Id),
                        field.Name,
                        PackageEncoding.Name<CustomFieldType>(field.Type),
                        field.Unit,
                        field.Position,
                        PackageEncoding.Time(field.CreatedAt));
                }
            }

            var ids = chosen.ConvertAll(field => field.Id);
            var choices = await db.CustomFieldChoices.Where(choice => choice.DeletedAt == null && ids.Contains(choice.FieldId))
                .OrderBy(choice => choice.Position)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            using var choiceTable = new PackageTable(package, transaction, T.CustomFieldChoices, "id", "field_id", "name", "position");
            foreach (var choice in choices)
            {
                choiceTable.Insert(PackageEncoding.Id(choice.Id), PackageEncoding.Id(choice.FieldId), choice.Name, choice.Position);
            }
        }

        private async Task<HashSet<Id<ModelRegistration>>> WriteModelsAsync(CancellationToken cancellationToken)
        {
            var wanted = models.ToList();
            var written = new HashSet<Id<ModelRegistration>>();
            using var table = new PackageTable(package, transaction, T.ModelRegistrations, "id", "provider_id", "model_name", "version", "file_hash", "embedding_dimension", "registered_at");
            foreach (var model in await db.Models.Where(model => wanted.Contains(model.Id)).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                written.Add(model.Id);
                table.Insert(
                    PackageEncoding.Id(model.Id),
                    model.ProviderId,
                    model.ModelName,
                    model.Version,
                    model.FileHash,
                    model.EmbeddingDimension,
                    PackageEncoding.Time(model.RegisteredAt));
            }

            return written;
        }

        private void WriteManifest(Guid packageId, DateTimeOffset now, string appVersion, Library library, int itemCount, IReadOnlyList<Id<ModelRegistration>> embeddings)
        {
            using var table = new PackageTable(package, transaction, T.Manifest, "key", "value");
            table.Insert(LibraryPackageFormat.ManifestKeys.FormatVersion, LibraryPackageFormat.CurrentVersion.ToString());
            table.Insert(LibraryPackageFormat.ManifestKeys.PackageId, packageId.ToString());
            table.Insert(LibraryPackageFormat.ManifestKeys.CreatedAt, PackageEncoding.Time(now));
            table.Insert(LibraryPackageFormat.ManifestKeys.AppName, LibraryPackageFormat.AppName);
            table.Insert(LibraryPackageFormat.ManifestKeys.AppVersion, appVersion);
            table.Insert(LibraryPackageFormat.ManifestKeys.AppPlatform, OperatingSystem.IsAndroid() ? "android" : "windows");
            table.Insert(LibraryPackageFormat.ManifestKeys.SourceSchemaVersion, library.SchemaVersion.ToString(CultureInfo.InvariantCulture));
            table.Insert(LibraryPackageFormat.ManifestKeys.SourceLibraryId, library.Id.Value.ToString());
            table.Insert(LibraryPackageFormat.ManifestKeys.Scope, LibraryPackageOptions.ToManifestValue(options.Scope));
            table.Insert(
                LibraryPackageFormat.ManifestKeys.EmbeddingModels,
                JsonSerializer.Serialize(embeddings.Select(id => id.Value.ToString()).ToArray(), DataAccessJsonContext.Default.StringArray));
            table.Insert(LibraryPackageFormat.ManifestKeys.ItemCount, itemCount.ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <summary>
    /// The prepared inserts of the per-item tables.
    /// </summary>
    private sealed class ItemTables(SqliteConnection package, SqliteTransaction transaction) : IDisposable
    {
        public PackageTable Items { get; } = new(
            package,
            transaction,
            T.Items,
            "id",
            "folder_id",
            "path",
            "media_type",
            "size_bytes",
            "file_created_at",
            "file_modified_at",
            "imported_at",
            "fingerprint",
            "content_hash",
            "perceptual_hash",
            "review_status",
            "review_status_changed_at",
            "review_outcome",
            "is_favorite",
            "favorite_changed_at",
            "source_status");

        public PackageTable TechnicalMetadata { get; } = new(
            package,
            transaction,
            T.TechnicalMetadata,
            "item_id",
            "width",
            "height",
            "orientation",
            "duration_ms",
            "frame_count",
            "loop_count",
            "frame_rate",
            "container_format",
            "mime_type",
            "video_codec",
            "audio_codec",
            "has_audio",
            "color_space",
            "bit_rate",
            "date_taken",
            "date_taken_offset_minutes",
            "date_taken_source",
            "camera_make",
            "camera_model",
            "lens_model",
            "latitude",
            "longitude",
            "altitude_meters",
            "raw_metadata_json",
            "warnings",
            "extracted_at");

        public PackageTable TechnicalFieldValues { get; } = new(package, transaction, T.TechnicalFieldValues, "item_id", "field", "value", "is_list", "other_form", "read_at");

        public PackageTable Keyframes { get; } = new(package, transaction, T.Keyframes, "id", "item_id", "keyframe_index", "timestamp_ms", "frame_number", "perceptual_hash");

        public PackageTable AnalysisRuns { get; } = new(
            package,
            transaction,
            T.AnalysisRuns,
            "id",
            "item_id",
            "analyzer",
            "provider_id",
            "model_id",
            "model_version",
            "prompt_version",
            "started_at",
            "completed_at",
            "rejected_at");

        public PackageTable AiFieldValues { get; } = new(
            package,
            transaction,
            T.AiFieldValues,
            "run_id",
            "item_id",
            "field",
            "value",
            "is_list",
            "other_form",
            "model_id",
            "confidence",
            "created_at");

        public PackageTable UserFieldValues { get; } = new(
            package,
            transaction,
            T.UserFieldValues,
            "item_id",
            "field",
            "value",
            "is_list",
            "other_form",
            "origin",
            "accepted_from",
            "suggestion_run_id",
            "updated_at");

        public PackageTable CustomFieldValues { get; } = new(
            package,
            transaction,
            T.CustomFieldValues,
            "item_id",
            "field_id",
            "value",
            "choice_id",
            "updated_at");

        public PackageTable TagAssignments { get; } = new(
            package,
            transaction,
            T.TagAssignments,
            "item_id",
            "tag",
            "source",
            "run_id",
            "model_id",
            "confidence",
            "origin",
            "accepted_from",
            "other_form",
            "other_form_derived",
            "created_at");

        public PackageTable TagRejections { get; } = new(package, transaction, T.TagRejections, "item_id", "tag", "rejected_from", "rejected_at");

        public PackageTable Transcripts { get; } = new(package, transaction, T.Transcripts, "item_id", "run_id", "kind", "language", "created_at");

        public PackageTable TranscriptSegments { get; } = new(package, transaction, T.TranscriptSegments, "item_id", "segment_index", "start_ms", "end_ms", "text");

        public PackageTable CollectionMemberships { get; } = new(package, transaction, T.CollectionMemberships, "collection_id", "item_id", "added_at", "position");

        public PackageTable Embeddings { get; } = new(
            package,
            transaction,
            T.Embeddings,
            "id",
            "item_id",
            "model_id",
            "kind",
            "keyframe_id",
            "dimension",
            "vector",
            "created_at");

        public void Dispose()
        {
            foreach (var table in new[]
            {
                Items, TechnicalMetadata, TechnicalFieldValues, Keyframes, AnalysisRuns, AiFieldValues, UserFieldValues, CustomFieldValues,
                TagAssignments, TagRejections, Transcripts, TranscriptSegments, CollectionMemberships, Embeddings,
            })
            {
                table.Dispose();
            }
        }
    }
}
