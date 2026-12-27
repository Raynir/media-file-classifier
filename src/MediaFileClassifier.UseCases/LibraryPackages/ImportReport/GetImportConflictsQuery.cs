using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.LibraryPackages;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediatR;

namespace MediaFileClassifier.UseCases.LibraryPackages.ImportReport;

/// <summary>
/// Reads the report's conflicts with what the library holds now for each (E07-S09-T04): the report stores only the
/// package's value, so "Yours" follows later edits.
/// </summary>
public sealed record GetImportConflictsQuery : IRequest<IReadOnlyList<ImportConflictEntry>>;

/// <summary>
/// One conflict and the library's current side of it.
/// </summary>
/// <param name="Conflict">The stored conflict, with the package's value.</param>
/// <param name="Item">The library item, or <see langword="null"/> when it is gone or was removed from the library.</param>
/// <param name="CurrentValue">A field conflict's current value; <see langword="null"/> when the field is empty now.</param>
/// <param name="CurrentFlag">Whether the item has the tag, is a favourite, or is reviewed, for those kinds.</param>
/// <param name="CurrentOutcome">A review conflict's current outcome.</param>
/// <param name="CurrentChangedAt">When the library's side last changed, when known.</param>
public sealed record ImportConflictEntry(
    PackageImportConflict Conflict,
    MediaItem? Item,
    FieldValue? CurrentValue = null,
    bool? CurrentFlag = null,
    ReviewOutcome? CurrentOutcome = null,
    DateTimeOffset? CurrentChangedAt = null)
{
    /// <summary>Gets the custom field, for a custom field value; it can have been deleted since.</summary>
    public CustomField? CustomField { get; init; }

    /// <summary>Gets the library's custom field value now, or <see langword="null"/> without one.</summary>
    public CustomFieldValue? CurrentCustomValue { get; init; }

    /// <summary>Gets the package's custom field value.</summary>
    public CustomFieldValue? IncomingCustomValue { get; init; }

    /// <summary>
    /// Gets a value indicating whether the package's value can be taken: not for a removed item, nor for a custom field
    /// that was deleted, or changed so that it can't hold the value, since the import.
    /// </summary>
    public bool CanTakeIncoming { get; init; } = Item is not null;
}

/// <summary>
/// Handles <see cref="GetImportConflictsQuery"/>.
/// </summary>
/// <param name="session">Holds the open library.</param>
public sealed class GetImportConflictsQueryHandler(ILibrarySession session)
    : IRequestHandler<GetImportConflictsQuery, IReadOnlyList<ImportConflictEntry>>
{
    private const int PageSize = 500;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ImportConflictEntry>> Handle(GetImportConflictsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (session.Current is not { } library)
        {
            return [];
        }

        var conflicts = await library.ImportReport.GetConflictsAsync(cancellationToken).ConfigureAwait(false);
        var items = new Dictionary<Id<MediaItem>, MediaItem>();
        var metadata = new Dictionary<Id<MediaItem>, ItemMetadata>();
        foreach (var ids in conflicts.Select(conflict => conflict.ItemId).Distinct().Chunk(PageSize))
        {
            foreach (var item in await library.Items.GetByIdsAsync(ids, cancellationToken).ConfigureAwait(false))
            {
                if (item.Status != MediaItemStatus.Excluded)
                {
                    items[item.Id] = item;
                }
            }

            foreach (var (id, value) in await library.Metadata.GetManyAsync(ids, cancellationToken).ConfigureAwait(false))
            {
                metadata[id] = value;
            }
        }

        var fields = conflicts.Any(conflict => conflict.Kind == PackageConflictKind.CustomField)
            ? (await library.CustomFields.GetAllAsync(includeDeleted: true, cancellationToken).ConfigureAwait(false)).ToDictionary(field => field.Field.Id)
            : [];
        return [.. conflicts.Select(conflict => conflict.Kind == PackageConflictKind.CustomField
            ? DescribeCustomField(conflict, items.GetValueOrDefault(conflict.ItemId), metadata.GetValueOrDefault(conflict.ItemId), fields)
            : Describe(conflict, items.GetValueOrDefault(conflict.ItemId), metadata.GetValueOrDefault(conflict.ItemId)))];
    }

    /// <summary>
    /// Tells whether a field can still take the package's value: neither it nor the choice was deleted, and the type is the same.
    /// </summary>
    /// <param name="definition">The field, if it exists.</param>
    /// <param name="incoming">The package's value.</param>
    /// <returns>Whether it can.</returns>
    internal static bool CanTake(CustomFieldDefinition? definition, CustomFieldValue? incoming) =>
        incoming is not null && definition is { Field.DeletedAt: null } && definition.Field.Type == incoming.Type
        && (incoming.ChoiceId is not { } choice || definition.Choices.Any(own => own.Id == choice && own.DeletedAt is null));

    private static ImportConflictEntry DescribeCustomField(
        PackageImportConflict conflict,
        MediaItem? item,
        ItemMetadata? metadata,
        Dictionary<Id<CustomField>, CustomFieldDefinition> fields)
    {
        var definition = conflict.CustomFieldId is { } id ? fields.GetValueOrDefault(id) : null;
        var incoming = CustomFieldValue.FromLogValue(conflict.Incoming);
        var choice = incoming?.ChoiceId is { } choiceId ? definition?.Choices.FirstOrDefault(own => own.Id == choiceId) : null;
        var current = item is not null && definition is not null ? metadata?.CustomValues.FirstOrDefault(entry => entry.FieldId == definition.Field.Id) : null;
        return new(conflict, item, CurrentChangedAt: current?.UpdatedAt)
        {
            CustomField = definition?.Field,
            CurrentCustomValue = current?.Value,
            IncomingCustomValue = incoming?.ChoiceId is { } named ? CustomFieldValue.FromChoice(named, choice?.Name) : incoming,
            CanTakeIncoming = item is not null && CanTake(definition, incoming),
        };
    }

    private static ImportConflictEntry Describe(PackageImportConflict conflict, MediaItem? item, ItemMetadata? metadata)
    {
        if (item is null)
        {
            return new(conflict, null);
        }

        return conflict.Kind switch
        {
            PackageConflictKind.UserValue when conflict.Field is { } field =>
                new(conflict, item, CurrentValue: metadata?.GetEffectiveValue(field)?.Value, CurrentChangedAt: metadata?.GetUserValue(field)?.UpdatedAt),
            PackageConflictKind.Tag when conflict.Tag is { } tag =>
                new(conflict, item, CurrentFlag: metadata?.GetEffectiveTags().Any(current => current.Tag == tag) == true),
            PackageConflictKind.Favorite => new(conflict, item, CurrentFlag: item.IsFavorite, CurrentChangedAt: item.FavoriteChangedAt),
            PackageConflictKind.ReviewStatus =>
                new(conflict, item, CurrentFlag: item.ReviewStatus == ReviewStatus.Reviewed, CurrentOutcome: item.ReviewOutcome, CurrentChangedAt: item.ReviewStatusChangedAt),
            _ => new(conflict, item),
        };
    }
}
