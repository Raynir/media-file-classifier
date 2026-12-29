using MediatR;

namespace MediaFileClassifier.UseCases.CustomFields;

/// <summary>
/// Published after custom fields or their choices were added, changed, reordered, deleted or brought back, so the editor,
/// the filters and the Sort menu read them again. Changed values of items are published as
/// <see cref="Metadata.ItemsMetadataChanged"/> after it.
/// </summary>
public sealed record CustomFieldsChanged : INotification;
