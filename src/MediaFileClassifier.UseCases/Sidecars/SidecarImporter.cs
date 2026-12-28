using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Libraries;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Sidecars;
using MediaFileClassifier.UseCases.Import.Stages;
using MediaFileClassifier.UseCases.Metadata;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediatR;
using Microsoft.Extensions.Logging;

namespace MediaFileClassifier.UseCases.Sidecars;

/// <summary>
/// Takes the title, description and keywords of a new file's XMP sidecar as user values (E07-S10-T05). A sidecar that
/// can't be read is logged and skipped: it never fails the import of its file.
/// </summary>
/// <param name="publisher">Announces the values.</param>
/// <param name="clock">The clock.</param>
/// <param name="logger">Logger.</param>
/// <param name="reader">Reads sidecars, or null on a platform without them.</param>
/// <param name="retryDelay">How long to wait for a sidecar that another program is writing.</param>
public sealed partial class SidecarImporter(
    IPublisher publisher,
    TimeProvider clock,
    ILogger<SidecarImporter> logger,
    ISidecarReader? reader = null,
    TimeSpan? retryDelay = null)
{
    /// <summary>
    /// How often a sidecar that another program is writing is tried.
    /// </summary>
    public const int MaxAttempts = 3;

    /// <summary>
    /// The default wait between two tries.
    /// </summary>
    public static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Reads the sidecar of a file that is imported for the first time, if the library's switch is on. Running it again
    /// after an interruption changes nothing.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="item">The file's item, before its technical metadata is stored.</param>
    /// <param name="folder">The item's folder.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the values are stored.</returns>
    public async Task ImportAsync(IOpenLibrary library, MediaItem item, IndexedFolder folder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(folder);

        if (reader is null || !library.Library.Settings.ReadsSidecars || ItemStage.GetLocalPath(folder, item) is not { } mediaPath)
        {
            return;
        }

        // Imported before, e.g. a file that failed when it was read again: its values are the user's own by now.
        if (item.Status != MediaItemStatus.Discovered
            && await library.Items.GetTechnicalMetadataAsync(item.Id, cancellationToken).ConfigureAwait(false) is not null)
        {
            return;
        }

        if (await ReadAsync(reader, mediaPath, cancellationToken).ConfigureAwait(false) is not { Status: SidecarReadStatus.Read } sidecar)
        {
            return;
        }

        var texts = GetTexts(sidecar, mediaPath);
        var tags = GetTags(sidecar, mediaPath);
        if (texts.Count == 0 && tags.Count == 0)
        {
            return;
        }

        // The other file of a RAW+JPEG pair can have the same keywords, and the pair is formed after this import.
        IReadOnlyList<Id<MediaItem>> sameName = await library.SidecarChanges.ListSameNameItemsAsync(item.Id, cancellationToken).ConfigureAwait(false);
        var removed = await GetRemovedAsync(library, [item.Id, .. sameName], cancellationToken).ConfigureAwait(false);
        texts.RemoveAll(text => removed.Contains(MetadataKey.Of(text.Field)));
        tags.RemoveAll(tag => removed.Contains(MetadataKey.Of(tag)));

        var fields = new HashSet<DescriptiveField>();
        var hasNewTags = false;
        var written = await library.Metadata.UpdateManyAsync(
            [item.Id],
            new MetadataOperation(MetadataOperationKind.Import) { Detail = new MetadataOperationDetail { Name = Path.GetFileName(sidecar.Path) } },
            metadata =>
            {
                var now = clock.GetUtcNow();
                foreach (var (field, text) in texts.Where(text => metadata.GetUserValue(text.Field) is null))
                {
                    metadata.EditValue(field, FieldValue.FromText(text), now);
                    fields.Add(field);
                }

                var own = metadata.Tags.Where(tag => tag.Source == MetadataSource.User).Select(tag => tag.Tag).ToHashSet();
                foreach (var tag in tags)
                {
                    if (own.Count < MetadataLimits.UserTagsPerItem && own.Add(tag))
                    {
                        metadata.AddTag(tag, now);
                        hasNewTags = true;
                    }
                }

                return hasNewTags || fields.Count > 0;
            },
            _ => { },
            cancellationToken).ConfigureAwait(false);
        if (written.Count == 0)
        {
            return;
        }

        try
        {
            var change = (fields.Count > 0 ? ItemMetadataChange.Fields : 0) | (hasNewTags ? ItemMetadataChange.Tags : 0);
            await publisher.Publish(new ItemsMetadataChanged(written, change) { Fields = fields }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The values are stored, so the import goes on.
            LogNotAnnounced(exception, mediaPath);
        }
    }

    // What the user took away in the app: tags and texts that the history names or the user rejected, and that the item
    // no longer shows.
    private static async Task<HashSet<MetadataKey>> GetRemovedAsync(IOpenLibrary library, IReadOnlyList<Id<MediaItem>> itemIds, CancellationToken cancellationToken)
    {
        var changed = await library.SidecarChanges.ReadKeysAsync(itemIds, 0, cancellationToken).ConfigureAwait(false);
        var removed = new HashSet<MetadataKey>();
        foreach (var (itemId, metadata) in await library.Metadata.GetManyAsync(itemIds, cancellationToken).ConfigureAwait(false))
        {
            HashSet<MetadataKey> gone = [.. metadata.Rejections.Select(rejection => MetadataKey.Of(rejection.Tag))];
            if (changed.TryGetValue(itemId, out var keys))
            {
                gone.UnionWith(keys);
            }

            gone.ExceptWith(metadata.GetEffectiveTags().Select(tag => MetadataKey.Of(tag.Tag)));
            gone.ExceptWith(new[] { DescriptiveField.Title, DescriptiveField.Description }.Where(field => HasText(metadata, field)).Select(MetadataKey.Of));
            removed.UnionWith(gone);
        }

        return removed;
    }

    private static bool HasText(ItemMetadata metadata, DescriptiveField field) =>
        metadata.GetEffectiveValue(field) is { Value: { IsList: false } value } && !string.IsNullOrWhiteSpace(value.Text);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sidecar of {Path} can't be read, so its values aren't imported: {Status}")]
    private partial void LogSkipped(string path, SidecarReadStatus status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading the sidecar of {Path} failed, so its values aren't imported")]
    private partial void LogFailed(Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sidecar of {Path} has {Count} keywords that can't be tags; they aren't imported")]
    private partial void LogKeywordsSkipped(string path, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The {Field} in the sidecar of {Path} is too long and isn't imported")]
    private partial void LogTextTooLong(DescriptiveField field, string path);

    [LoggerMessage(Level = LogLevel.Error, Message = "The sidecar values of {Path} are stored, but announcing them failed")]
    private partial void LogNotAnnounced(Exception exception, string path);

    // Null when it failed in a way the reader has no status for, such as an invalid path.
    private async Task<SidecarReadResult?> ReadAsync(ISidecarReader source, string mediaPath, CancellationToken cancellationToken)
    {
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                var result = await source.ReadAsync(mediaPath, cancellationToken).ConfigureAwait(false);
                if (result.Status == SidecarReadStatus.InUse && attempt < MaxAttempts)
                {
                    await Task.Delay(retryDelay ?? DefaultRetryDelay, clock, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (result.Status is not (SidecarReadStatus.Read or SidecarReadStatus.NotFound))
                {
                    LogSkipped(mediaPath, result.Status);
                }

                return result;
            }
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
        {
            LogFailed(exception, mediaPath);
            return null;
        }
    }

    // A shortened text would replace the whole one in the sidecar at the next write, so a long one is left out.
    private List<(DescriptiveField Field, string Text)> GetTexts(SidecarReadResult sidecar, string mediaPath)
    {
        var texts = new List<(DescriptiveField Field, string Text)>();
        foreach (var (field, text) in new[] { (DescriptiveField.Title, sidecar.Title), (DescriptiveField.Description, sidecar.Description) })
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            if (text.Trim().Length > MetadataLimits.TextLength(field))
            {
                LogTextTooLong(field, mediaPath);
                continue;
            }

            texts.Add((field, text));
        }

        return texts;
    }

    // The keywords keep their spelling: a cleaned one would be added to the sidecar beside the original. One that the
    // tag editor refuses is left out.
    private List<TagName> GetTags(SidecarReadResult sidecar, string mediaPath)
    {
        List<TagName> tags = [.. sidecar.Keywords.Where(keyword => !string.IsNullOrWhiteSpace(keyword)).Select(TagName.From).Distinct()];
        var skipped = tags.RemoveAll(tag => tag.Value.Length > MetadataLimits.TagLength
            || tag.Value.Any(character => char.IsControl(character) || character is ',' or ';')
            || MetadataValidator.CleanTag(tag.Value).Error is not null);
        skipped += Math.Max(0, tags.Count - MetadataLimits.UserTagsPerItem);
        if (skipped > 0)
        {
            LogKeywordsSkipped(mediaPath, skipped);
        }

        return tags;
    }
}
