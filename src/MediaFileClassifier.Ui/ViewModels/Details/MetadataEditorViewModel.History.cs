using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;

namespace MediaFileClassifier.Ui.ViewModels.Details;

/// <summary>
/// The staged changes a restore from the history would get in the way of (E07-S07, section 4): those of the same fields,
/// or of the tags. The other staged changes stay as they are.
/// </summary>
public sealed partial class MetadataEditorViewModel
{
    /// <summary>
    /// Tells whether changes of these values are staged.
    /// </summary>
    /// <param name="keys">The values.</param>
    /// <returns><see langword="true"/> if they are.</returns>
    internal bool HasStaged(IReadOnlyList<MetadataKey> keys) =>
        StagedFields(keys).Any() || StagedTags(keys) || CustomFields.Staged(keys).Any();

    /// <summary>
    /// Saves the staged changes of these values only.
    /// </summary>
    /// <param name="keys">The values.</param>
    /// <returns><see langword="false"/> if they weren't saved; they stay staged, with the reason shown.</returns>
    internal async Task<bool> SaveStagedAsync(IReadOnlyList<MetadataKey> keys)
    {
        if (ItemId is not { } id || IsSaving)
        {
            return false;
        }

        var saved = StagedFields(keys).Select(field => field.Field).ToHashSet();
        var savedTags = StagedTags(keys);
        var custom = CustomFields.Staged(keys).ToList();
        if (custom.Any(input => input.Error is not null))
        {
            return false;
        }

        var edits = BuildEdits(StagedFields(keys), savedTags);
        edits.AddRange(custom.Select(input => input.ToEdit()).OfType<MetadataEdit>());
        if (edits.Count == 0)
        {
            return true;
        }

        IsSaving = true;
        SaveError = null;
        try
        {
            var result = await sender.Send(new EditMetadataCommand([id], edits, Review: SaveReview));
            if (result.Error is { } error)
            {
                ShowError(error);
                return false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogSaveFailed(logger, ex);
            SaveError = localizer.Get("Editor_Error_SaveFailed");
            return false;
        }
        finally
        {
            IsSaving = false;
        }

        if (ItemId != id)
        {
            return false;
        }

        DiscardStaged(keys);
        if (!IsDirty)
        {
            await LoadAsync(id);
        }
        else
        {
            // Other values stay staged; the saved ones still show what was there before the save.
            await MergeChangesAsync(saved, savedTags);
        }

        return true;
    }

    /// <summary>
    /// Drops the staged changes of these values only.
    /// </summary>
    /// <param name="keys">The values.</param>
    internal void DiscardStaged(IReadOnlyList<MetadataKey> keys)
    {
        foreach (var field in StagedFields(keys).ToList())
        {
            field.Discard();
        }

        foreach (var input in CustomFields.Staged(keys).ToList())
        {
            input.Discard();
        }

        if (StagedTags(keys))
        {
            ApplyTags(shown);
            NewTagText = string.Empty;
            TagError = null;
        }

        UpdateDirty();
    }

    private IEnumerable<Ui.Details.EditableFieldViewModel> StagedFields(IReadOnlyList<MetadataKey> keys) =>
        AllFields.Where(field => field.IsDirty && keys.Contains(MetadataKey.Of(field.Field)));

    private bool StagedTags(IReadOnlyList<MetadataKey> keys) => keys.Any(key => key.Tag is not null) && Tags.Any(chip => chip.IsStaged);
}
