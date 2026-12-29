using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Domain.Metadata.History;

namespace MediaFileClassifier.Ui.ViewModels.CustomFields;

/// <summary>
/// A field in the list.
/// </summary>
/// <param name="Id">The field.</param>
/// <param name="Name">The name.</param>
/// <param name="TypeText">The type's name.</param>
/// <param name="CountText">The items with a value, or a dash.</param>
/// <param name="AccessibleName">What a screen reader says.</param>
public sealed record CustomFieldRow(Id<CustomField> Id, string Name, string TypeText, string CountText, string AccessibleName);

/// <summary>
/// A field under "Recently deleted".
/// </summary>
/// <param name="FieldId">The field.</param>
/// <param name="Name">The name.</param>
/// <param name="OperationId">The deletion to undo.</param>
/// <param name="Text">The name, type, values and day.</param>
public sealed record DeletedCustomFieldRow(Id<CustomField> FieldId, string Name, Id<MetadataOperation> OperationId, string Text);

/// <summary>
/// A type in the type box.
/// </summary>
/// <param name="Type">The type.</param>
/// <param name="Name">The name.</param>
/// <param name="Line">The name with what it holds.</param>
public sealed record CustomFieldTypeOption(CustomFieldType Type, string Name, string Line);

/// <summary>
/// A choice of the field being edited.
/// </summary>
public sealed partial class CustomFieldChoiceRow : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CustomFieldChoiceRow"/> class.
    /// </summary>
    /// <param name="id">The choice, or <see langword="null"/> for a new one.</param>
    /// <param name="name">The name.</param>
    /// <param name="count">The items that use it.</param>
    /// <param name="accessibleName">What a screen reader says.</param>
    /// <param name="renameName">The rename button's name.</param>
    /// <param name="deleteName">The delete button's name.</param>
    public CustomFieldChoiceRow(Id<CustomFieldChoice>? id, string name, int count, string accessibleName, string renameName, string deleteName)
    {
        Id = id;
        Name = name;
        Count = count;
        AccessibleName = accessibleName;
        RenameName = renameName;
        DeleteName = deleteName;
    }

    /// <summary>
    /// Gets the choice, or <see langword="null"/> for one that isn't saved.
    /// </summary>
    public Id<CustomFieldChoice>? Id { get; }

    /// <summary>
    /// Gets or sets the items that use the choice.
    /// </summary>
    [ObservableProperty]
    public partial int Count { get; set; }

    /// <summary>
    /// Gets or sets the name as it will be saved.
    /// </summary>
    [ObservableProperty]
    public partial string Name { get; set; }

    /// <summary>
    /// Gets or sets what a screen reader says.
    /// </summary>
    [ObservableProperty]
    public partial string AccessibleName { get; set; }

    /// <summary>
    /// Gets or sets the rename button's name.
    /// </summary>
    [ObservableProperty]
    public partial string RenameName { get; set; }

    /// <summary>
    /// Gets or sets the delete button's name.
    /// </summary>
    [ObservableProperty]
    public partial string DeleteName { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the name is being typed.
    /// </summary>
    [ObservableProperty]
    public partial bool IsRenaming { get; set; }

    /// <summary>
    /// Gets or sets the name being typed.
    /// </summary>
    [ObservableProperty]
    public partial string EditName { get; set; } = string.Empty;
}
