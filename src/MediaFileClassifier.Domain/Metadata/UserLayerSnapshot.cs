using MediaFileClassifier.Domain.Metadata.CustomFields;

namespace MediaFileClassifier.Domain.Metadata;

/// <summary>
/// What the user owns of one item's metadata at a moment (E07-S03-T03): the user's field values, user tags, tombstones
/// and the new AI suggestions on tags. Taken before a bulk edit and written back by Undo. It is immutable and holds
/// no AI runs or file values: the bulk edit doesn't touch them.
/// </summary>
/// <param name="UserValues">The user-owned field values, with their suggestion flags.</param>
/// <param name="UserTags">The tags the user wrote or accepted.</param>
/// <param name="Rejections">The tag tombstones.</param>
/// <param name="TagSuggestions">The new AI suggestions on tags.</param>
public sealed record UserLayerSnapshot(
    IReadOnlyList<UserFieldValue> UserValues,
    IReadOnlyList<TagAssignment> UserTags,
    IReadOnlyList<TagRejection> Rejections,
    IReadOnlyList<TagSuggestion> TagSuggestions)
{
    /// <summary>
    /// Gets the values of custom fields.
    /// </summary>
    public IReadOnlyList<CustomFieldEntry> CustomValues { get; init; } = [];

    /// <summary>
    /// Copies the layer for another item of the same photo (MFC-675), e.g. the picture a RAW file is hidden behind.
    /// Suggestions belong to an item's own AI runs, so the other item keeps the ones it has.
    /// </summary>
    /// <param name="target">The other item, as it is now.</param>
    /// <returns>The layer, to restore on that item.</returns>
    public UserLayerSnapshot For(ItemMetadata target)
    {
        ArgumentNullException.ThrowIfNull(target);

        return new UserLayerSnapshot(
            [.. UserValues.Select(value => new UserFieldValue(target.ItemId, value.Field, value.Value, value.Origin, value.AcceptedFrom, value.UpdatedAt, null))],
            [.. UserTags.Select(tag => new TagAssignment(target.ItemId, tag.Tag, tag.Source, null, null, null, tag.Origin, tag.AcceptedFrom, tag.CreatedAt, tag.OtherForm, tag.IsOtherFormDerived))],
            [.. Rejections.Select(rejection => rejection with { ItemId = target.ItemId })],
            [.. target.CaptureUserLayer().TagSuggestions])
        {
            CustomValues = CustomValues,
        };
    }

    /// <summary>
    /// Adds what only another item's layer has, for a photo with several files: this layer's values win.
    /// </summary>
    /// <param name="other">The other layer.</param>
    /// <returns>Both layers.</returns>
    public UserLayerSnapshot FilledFrom(UserLayerSnapshot other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return this with
        {
            UserValues = [.. UserValues, .. other.UserValues.Where(value => UserValues.All(own => own.Field != value.Field))],
            UserTags = [.. UserTags, .. other.UserTags.Where(tag => UserTags.All(own => own.Tag != tag.Tag) && Rejections.All(own => own.Tag != tag.Tag))],
            CustomValues = [.. CustomValues, .. other.CustomValues.Where(value => CustomValues.All(own => own.FieldId != value.FieldId))],
        };
    }
}
