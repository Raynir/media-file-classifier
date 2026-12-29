using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.UseCases.Metadata.EditMetadata;

/// <content>
/// Carrying edits of a hidden RAW file to the picture of its pair (MFC-675).
/// </content>
public abstract partial record MetadataEdit
{
    /// <summary>
    /// Gets a value indicating whether the edit is a carried tag, which counts towards the tag limit.
    /// </summary>
    internal virtual bool MayAddTags => false;

    /// <summary>
    /// Translates edits of a RAW file into edits of its picture. What the user wrote is repeated there. An edit about the RAW
    /// file's own AI results becomes the values and tags it accepted: the picture's AI results are others, which nobody saw.
    /// </summary>
    /// <param name="edits">The edits.</param>
    /// <param name="raw">The RAW file's metadata, loaded for this: the edits are tried on it.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The picture's edits.</returns>
    internal static IEnumerable<MetadataEdit> Carry(IReadOnlyList<MetadataEdit> edits, ItemMetadata raw, DateTimeOffset now)
    {
        foreach (var edit in edits)
        {
            var before = raw.CaptureUserLayer();
            edit.ApplyTo(raw, now);
            if (edit is SetField or RevertField or SetCustomField or AddTag or RemoveTag or RejectTag)
            {
                yield return edit;
                continue;
            }

            var after = raw.CaptureUserLayer();
            foreach (var value in after.UserValues.Where(value => before.UserValues.FirstOrDefault(old => old.Field == value.Field)?.Value != value.Value
                || (value.Origin == UserValueOrigin.Accepted && before.UserValues.All(old => old.Field != value.Field))))
            {
                yield return new SetField(value.Field, value.Value);
            }

            foreach (var tag in after.UserTags.Where(tag => before.UserTags.All(old => old.Tag != tag.Tag)))
            {
                yield return new AddAcceptedTag(tag);
            }

            // Accepting that the AI dropped a tag removes it.
            foreach (var tag in before.UserTags.Where(tag => after.UserTags.All(own => own.Tag != tag.Tag)))
            {
                yield return new RemoveTag(tag.Tag);
            }
        }
    }

    private sealed record AddAcceptedTag(TagAssignment Accepted) : MetadataEdit
    {
        internal override bool MayAddTags => true;

        internal override bool ApplyTo(ItemMetadata metadata, DateTimeOffset now)
        {
            if (metadata.Tags.Any(assigned => assigned.Source == MetadataSource.User && assigned.Tag == Accepted.Tag))
            {
                return false;
            }

            metadata.AddTag(Accepted.Tag, now, Accepted.OtherForm, Accepted.IsOtherFormDerived);
            return true;
        }
    }
}
