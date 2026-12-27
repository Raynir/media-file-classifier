using System.Text.Json;
using System.Text.RegularExpressions;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;

namespace MediaFileClassifier.UseCases.LibraryPackages.FlatExport;

/// <summary>
/// Writes a flat file with one row per item (E07-S08-T03, D927): the effective values the app shows (the user's edit
/// first, then the AI's), tags, collections and the file's basics. It holds no absolute path: only the file name, the
/// path inside the folder and the folder's last name. It builds the file next to the destination and renames it, like
/// the package writer, so a failure or a cancel leaves the destination as it was.
/// </summary>
public static partial class FlatExportWriter
{
    private const int PageSize = 500;

    /// <summary>
    /// Gets the columns, in file order: the item's basics, a column for each descriptive field but the transcript, then
    /// <c>has_transcript</c>, <c>tags</c> and <c>collections</c>. Custom fields follow: a column each in CSV, and the
    /// <see cref="CustomFieldsProperty"/> object in JSON.
    /// </summary>
    public static IReadOnlyList<string> Columns { get; } =
    [
        "id", "file_name", "relative_path", "folder", "media_type", "size_bytes", "created_at", "modified_at", "favorite",
        "reviewed", "review_outcome", "width", "height", "duration_seconds", "date_taken", "camera",
        .. DescriptiveFields.All.Where(field => field != DescriptiveField.Transcript).Select(ColumnName),
        "has_transcript", "tags", "collections",
    ];

    /// <summary>
    /// The JSON property with the item's custom field values by the field's name.
    /// </summary>
    public const string CustomFieldsProperty = "customFields";

    /// <summary>
    /// Writes the file.
    /// </summary>
    /// <param name="library">The open library.</param>
    /// <param name="format"><see cref="ExportFormat.Csv"/> or <see cref="ExportFormat.Json"/>.</param>
    /// <param name="options">The scope; embeddings don't apply.</param>
    /// <param name="destination">The file to create or replace; its folder exists.</param>
    /// <param name="progress">Told after each page of items.</param>
    /// <param name="cancellationToken">Cancels the export and removes the temporary file.</param>
    /// <returns>What was written.</returns>
    public static async Task<LibraryPackageResult> WriteAsync(
        IOpenLibrary library,
        ExportFormat format,
        LibraryPackageOptions options,
        string destination,
        IProgress<LibraryPackageProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        if (format == ExportFormat.Package)
        {
            throw new ArgumentException("A flat export is CSV or JSON.", nameof(format));
        }

        var folders = (await library.Folders.GetAllAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(folder => folder.Id);
        var collections = (await library.Collections.GetAllAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(collection => collection.Id, collection => collection.Name);
        IReadOnlyList<CustomField> customFields = [.. (await library.CustomFields.GetAllAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Select(definition => definition.Field)];
        var items = await ItemsAsync(library, options, cancellationToken).ConfigureAwait(false);
        progress?.Report(new LibraryPackageProgress(0, items.Count));

        var temp = Path.Combine(Path.GetDirectoryName(destination)!, $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
            {
                if (format == ExportFormat.Csv)
                {
                    await WriteCsvAsync(library, items, folders, collections, customFields, stream, progress, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await WriteJsonAsync(library, items, folders, collections, customFields, stream, progress, cancellationToken).ConfigureAwait(false);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temp, destination, overwrite: true);
            return new LibraryPackageResult(Guid.Empty, items.Count, [], new FileInfo(destination).Length);
        }
        catch
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Not ours to delete, or still in use: leave it.
            }

            throw;
        }
    }

    /// <summary>
    /// Builds one item's cells, in <see cref="Columns"/> order.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="folder">The item's folder, if known.</param>
    /// <param name="metadata">The item's metadata.</param>
    /// <param name="technical">The item's technical metadata, if read.</param>
    /// <param name="collectionNames">The names of the collections holding the item.</param>
    /// <returns>The cells.</returns>
    public static IReadOnlyList<object?> Row(
        MediaItem item,
        IndexedFolder? folder,
        ItemMetadata metadata,
        TechnicalMetadata? technical,
        IReadOnlyList<string> collectionNames)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(collectionNames);

        List<object?> cells =
        [
            item.Id.ToString(),
            item.Path.FileName,
            item.Path.Value,
            folder is null ? null : FolderLabel(folder.DisplayPath),
            item.MediaType.ToString(),
            item.SizeBytes,
            item.FileCreatedAt,
            item.FileModifiedAt,
            item.IsFavorite,
            item.ReviewStatus == ReviewStatus.Reviewed,
            item.ReviewOutcome?.ToString(),
            technical?.DisplayWidth,
            technical?.DisplayHeight,
            technical?.Duration?.TotalSeconds,
            technical?.DateTaken,
            string.Join(' ', new[] { technical?.CameraMake, technical?.CameraModel }.Where(part => !string.IsNullOrWhiteSpace(part))) is { Length: > 0 } camera ? camera : null,
        ];
        foreach (var field in DescriptiveFields.All.Where(field => field != DescriptiveField.Transcript))
        {
            cells.Add(metadata.GetEffectiveValue(field)?.Value is { } value ? (value.IsList ? value.Items : value.Text) : null);
        }

        cells.Add(metadata.GetEffectiveValue(DescriptiveField.Transcript) is not null);
        cells.Add((IReadOnlyList<string>)[.. metadata.GetEffectiveTags().Select(tag => tag.Tag.Value).Order(StringComparer.CurrentCultureIgnoreCase)]);
        cells.Add(collectionNames);
        return cells;
    }

    // A number stays a number, so it isn't guarded as text and JSON has no quotes around it.
    private static object? CustomCell(ItemMetadata metadata, CustomField field) => metadata.GetCustomValue(field.Id) switch
    {
        null => null,
        { Type: CustomFieldType.Number, Number: { } number } => (decimal)number,
        { Rating: { } stars } => stars,
        { } value => CustomFieldFormat.ToInvariantText(value),
    };

    private static string ColumnName(DescriptiveField field) => Words().Replace(field.ToString(), "$1_$2").ToLowerInvariant();

    [GeneratedRegex("([a-z0-9])([A-Z])")]
    private static partial Regex Words();

    // The folder's last name, so no absolute path of this computer is in the file.
    private static string FolderLabel(string displayPath)
    {
        var trimmed = displayPath.TrimEnd('\\', '/');
        var cut = trimmed.LastIndexOfAny(['\\', '/']);
        return cut < 0 ? trimmed : trimmed[(cut + 1)..];
    }

    private static async Task<List<MediaItem>> ItemsAsync(IOpenLibrary library, LibraryPackageOptions options, CancellationToken cancellationToken)
    {
        List<MediaItem> items = [];
        switch (options.Scope)
        {
            case PackageScope.Library:
                for (var offset = 0; ; offset += PageSize)
                {
                    var page = await library.Items.GetPageAsync(offset, PageSize, cancellationToken).ConfigureAwait(false);
                    items.AddRange(page);
                    if (page.Count < PageSize)
                    {
                        break;
                    }
                }

                break;
            case PackageScope.Folders:
                foreach (var folderId in options.FolderIds ?? [])
                {
                    items.AddRange(await library.Items.GetByFolderAsync(folderId, cancellationToken).ConfigureAwait(false));
                }

                break;
            case PackageScope.Selection:
                foreach (var ids in (options.ItemIds ?? []).Chunk(PageSize))
                {
                    items.AddRange(await library.Items.GetByIdsAsync(ids, cancellationToken).ConfigureAwait(false));

                    // The RAW files hidden behind the selected pictures: every file has its own row (E03-S08-T06).
                    var hidden = await library.Pairs.GetPairsAsync(ids, cancellationToken).ConfigureAwait(false);
                    items.AddRange(await library.Items.GetByIdsAsync([.. hidden.Select(pair => pair.ItemId)], cancellationToken).ConfigureAwait(false));
                }

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(options), options.Scope, "Unknown export scope.");
        }

        return [.. items.Where(item => item.Status != MediaItemStatus.Excluded).DistinctBy(item => item.Id)];
    }

    private static async Task WriteCsvAsync(
        IOpenLibrary library,
        List<MediaItem> items,
        Dictionary<Id<IndexedFolder>, IndexedFolder> folders,
        Dictionary<Id<Collection>, string> collections,
        IReadOnlyList<CustomField> customFields,
        Stream stream,
        IProgress<LibraryPackageProgress>? progress,
        CancellationToken cancellationToken)
    {
        // The user chose these names, so they are guarded like any text.
        var writer = FlatExportFile.StartCsv(stream, [.. Columns, .. customFields.Select(field => FlatExportFile.CsvText(field.Name))]);
        await using (writer.ConfigureAwait(false))
        {
            await ForEachRowAsync(library, items, folders, collections, progress, cancellationToken, (row, metadata) => FlatExportFile.WriteCsvRow(writer, [.. row, .. customFields.Select(field => CustomCell(metadata, field))])).ConfigureAwait(false);
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task WriteJsonAsync(
        IOpenLibrary library,
        List<MediaItem> items,
        Dictionary<Id<IndexedFolder>, IndexedFolder> folders,
        Dictionary<Id<Collection>, string> collections,
        IReadOnlyList<CustomField> customFields,
        Stream stream,
        IProgress<LibraryPackageProgress>? progress,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<string> columns = [.. Columns, CustomFieldsProperty];
        var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        await using (json.ConfigureAwait(false))
        {
            json.WriteStartArray();
            await ForEachRowAsync(library, items, folders, collections, progress, cancellationToken, (row, metadata) =>
            {
                IReadOnlyList<KeyValuePair<string, object?>> custom = [.. customFields.Select(field => KeyValuePair.Create(field.Name, CustomCell(metadata, field)))];
                FlatExportFile.WriteJsonRow(json, columns, [.. row, custom]);
            }).ConfigureAwait(false);
            json.WriteEndArray();
            await json.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ForEachRowAsync(
        IOpenLibrary library,
        List<MediaItem> items,
        Dictionary<Id<IndexedFolder>, IndexedFolder> folders,
        Dictionary<Id<Collection>, string> collections,
        IProgress<LibraryPackageProgress>? progress,
        CancellationToken cancellationToken,
        Action<IReadOnlyList<object?>, ItemMetadata> write)
    {
        var written = 0;
        foreach (var page in items.Chunk(PageSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ids = page.Select(item => item.Id).ToList();
            var metadata = await library.Metadata.GetManyAsync(ids, cancellationToken).ConfigureAwait(false);
            var memberships = (await library.Collections.GetMembershipsAsync(ids, cancellationToken).ConfigureAwait(false)).ToLookup(membership => membership.ItemId);
            foreach (var item in page)
            {
                var technical = await library.Items.GetTechnicalMetadataAsync(item.Id, cancellationToken).ConfigureAwait(false);
                IReadOnlyList<string> names = [.. memberships[item.Id]
                    .Select(membership => collections.GetValueOrDefault(membership.CollectionId))
                    .OfType<string>()
                    .Order(StringComparer.CurrentCultureIgnoreCase)];
                write(Row(item, folders.GetValueOrDefault(item.FolderId), metadata[item.Id], technical, names), metadata[item.Id]);
            }

            written += page.Length;
            progress?.Report(new LibraryPackageProgress(written, items.Count));
        }
    }
}
