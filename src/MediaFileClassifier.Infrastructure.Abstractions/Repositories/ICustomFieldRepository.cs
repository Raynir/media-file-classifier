using System.Globalization;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;

namespace MediaFileClassifier.Infrastructure.Abstractions.Repositories;

/// <summary>
/// The custom fields of a library: their definitions, and the changes of a definition that rewrite the items' values
/// (E07-S06). Values of single items are read and written with the item's metadata, through
/// <see cref="IItemMetadataRepository"/>.
/// </summary>
/// <remarks>
/// A change that rewrites values is one transaction with its log entries: a cancelled or failed one leaves everything as
/// it was, and other writes wait for it. The callers check names and limits.
/// </remarks>
public interface ICustomFieldRepository
{
    /// <summary>
    /// Reads the fields in their order, each with its choices in theirs.
    /// </summary>
    /// <param name="includeDeleted">Whether to include deleted fields and choices, for the names in the edit history.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The fields.</returns>
    Task<IReadOnlyList<CustomFieldDefinition>> GetAllAsync(bool includeDeleted = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts the shown items that have a value.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The counts per field and choice.</returns>
    Task<CustomFieldUsage> GetUsageAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the deleted fields that can be brought back, the last deleted first.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The fields.</returns>
    Task<IReadOnlyList<DeletedCustomField>> GetDeletedAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a field after the others.
    /// </summary>
    /// <param name="field">The field; its position is set here.</param>
    /// <param name="choices">The choices of a choice field, in order.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the field is stored.</returns>
    Task AddAsync(CustomField field, IReadOnlyList<string> choices, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a choice at the end of a field's list, unless there is one with the name.
    /// </summary>
    /// <param name="fieldId">The field.</param>
    /// <param name="name">The name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The new or existing choice, or <see langword="null"/> when there is no such choice field.</returns>
    Task<CustomFieldChoice?> AddChoiceAsync(Id<CustomField> fieldId, string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes the order of the fields.
    /// </summary>
    /// <param name="fieldIds">The fields in their new order. Fields that aren't named follow in the order they had.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the order is stored.</returns>
    Task ReorderAsync(IReadOnlyList<Id<CustomField>> fieldIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds the values that don't fit another type.
    /// </summary>
    /// <param name="fieldId">The field.</param>
    /// <param name="type">The new type.</param>
    /// <param name="culture">The format numbers and dates are read and written in.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What was found.</returns>
    Task<CustomFieldTypeCheck> CheckTypeAsync(Id<CustomField> fieldId, CustomFieldType type, CultureInfo culture, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores a field's name, unit, choices and type. A new type converts the values, as one logged operation.
    /// </summary>
    /// <param name="update">The field as it should be.</param>
    /// <param name="operation">The operation of a type change.</param>
    /// <param name="culture">The format numbers and dates are read and written in.</param>
    /// <param name="progress">Reports the values converted.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items changed; nothing was stored when some values don't fit or the field is gone.</returns>
    Task<CustomFieldChangeResult> UpdateAsync(
        CustomFieldUpdate update,
        MetadataOperation operation,
        CultureInfo culture,
        IProgress<CustomFieldProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a field with its values.
    /// </summary>
    /// <param name="fieldId">The field.</param>
    /// <param name="operation">The operation, which <see cref="UndoAsync"/> takes back.</param>
    /// <param name="progress">Reports the values removed.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items changed.</returns>
    Task<CustomFieldChangeResult> DeleteAsync(
        Id<CustomField> fieldId,
        MetadataOperation operation,
        IProgress<CustomFieldProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a choice, and removes it from its items or gives them another one.
    /// </summary>
    /// <param name="choiceId">The choice.</param>
    /// <param name="replacementId">The choice its items get, or <see langword="null"/> for none.</param>
    /// <param name="operation">The operation, which <see cref="UndoAsync"/> takes back.</param>
    /// <param name="progress">Reports the values changed.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items changed.</returns>
    Task<CustomFieldChangeResult> DeleteChoiceAsync(
        Id<CustomFieldChoice> choiceId,
        Id<CustomFieldChoice>? replacementId,
        MetadataOperation operation,
        IProgress<CustomFieldProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes back a type change, or the deletion of a field or choice, also one that no item was affected by.
    /// </summary>
    /// <param name="operationId">The operation.</param>
    /// <param name="culture">The format numbers and dates are read and written in.</param>
    /// <param name="progress">Reports the values put back.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The items changed; nothing was stored when the status isn't <see cref="CustomFieldChangeStatus.Done"/>.</returns>
    Task<CustomFieldChangeResult> UndoAsync(
        Id<MetadataOperation> operationId,
        CultureInfo culture,
        IProgress<CustomFieldProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// A custom field with its choices.
/// </summary>
/// <param name="Field">The field.</param>
/// <param name="Choices">The choices in order; empty for other types.</param>
public sealed record CustomFieldDefinition(CustomField Field, IReadOnlyList<CustomFieldChoice> Choices);

/// <summary>
/// How many shown items have a value.
/// </summary>
/// <param name="Fields">The items per field; a field without any is missing.</param>
/// <param name="Choices">The items per choice; an unused choice is missing.</param>
public sealed record CustomFieldUsage(IReadOnlyDictionary<Id<CustomField>, int> Fields, IReadOnlyDictionary<Id<CustomFieldChoice>, int> Choices);

/// <summary>
/// A deleted field that can be brought back.
/// </summary>
/// <param name="Field">The field.</param>
/// <param name="OperationId">The operation to undo.</param>
/// <param name="ItemCount">The items that had a value.</param>
public sealed record DeletedCustomField(CustomField Field, Id<MetadataOperation> OperationId, int ItemCount);

/// <summary>
/// A field as it should be.
/// </summary>
/// <param name="FieldId">The field.</param>
/// <param name="Name">The name.</param>
/// <param name="Type">The type.</param>
/// <param name="Unit">The unit of a number.</param>
/// <param name="Choices">The choices in their new order: those with an ID are renamed, the others added. Existing ones that aren't named follow in the order they had.</param>
public sealed record CustomFieldUpdate(Id<CustomField> FieldId, string Name, CustomFieldType Type, string? Unit, IReadOnlyList<CustomFieldChoiceUpdate> Choices);

/// <summary>
/// A choice as it should be.
/// </summary>
/// <param name="Id">The choice, or <see langword="null"/> for a new one.</param>
/// <param name="Name">The name.</param>
public sealed record CustomFieldChoiceUpdate(Id<CustomFieldChoice>? Id, string Name);

/// <summary>
/// Whether the values of a field fit another type.
/// </summary>
/// <param name="ValueCount">The values of shown items. Those of removed and hidden items never stand in the way; one that doesn't fit is cleared.</param>
/// <param name="NotFitting">The shown items whose value doesn't fit.</param>
/// <param name="ChoiceCount">For a change to a choice field, the choices it would have, without those only removed and hidden items need.</param>
public sealed record CustomFieldTypeCheck(int ValueCount, IReadOnlyList<Id<MediaItem>> NotFitting, int ChoiceCount)
{
    /// <summary>
    /// Gets a value indicating whether there would be more choices than a field can have.
    /// </summary>
    public bool HasTooManyChoices => ChoiceCount > CustomFieldLimits.Choices;

    /// <summary>
    /// Gets a value indicating whether the type can be changed.
    /// </summary>
    public bool Fits => NotFitting.Count == 0 && !HasTooManyChoices;
}

/// <summary>
/// How a change of a definition ended.
/// </summary>
public enum CustomFieldChangeStatus
{
    /// <summary>It's stored.</summary>
    Done,

    /// <summary>The field, choice or operation doesn't exist, or was undone already.</summary>
    NotFound,

    /// <summary>Some values don't fit the type.</summary>
    DoesNotFit,

    /// <summary>The field was deleted or got another type since, which has to be undone first.</summary>
    ChangedSince,
}

/// <summary>
/// The outcome of a change of a definition.
/// </summary>
/// <param name="Status">How it ended.</param>
/// <param name="ChangedItemIds">The items whose values changed.</param>
/// <param name="FieldId">The field, if it was found.</param>
/// <param name="Check">The values that don't fit, for <see cref="CustomFieldChangeStatus.DoesNotFit"/>.</param>
/// <param name="SkippedItems">The items an undo left alone, since they were changed after the operation.</param>
public sealed record CustomFieldChangeResult(
    CustomFieldChangeStatus Status,
    IReadOnlyList<Id<MediaItem>> ChangedItemIds,
    Id<CustomField>? FieldId = null,
    CustomFieldTypeCheck? Check = null,
    int SkippedItems = 0);

/// <summary>
/// Progress of a change that rewrites values.
/// </summary>
/// <param name="Done">The items done.</param>
/// <param name="Total">The items to do.</param>
public readonly record struct CustomFieldProgress(int Done, int Total);
