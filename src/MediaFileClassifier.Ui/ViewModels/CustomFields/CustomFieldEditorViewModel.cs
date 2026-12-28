using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.CustomFields;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.CustomFields;

namespace MediaFileClassifier.Ui.ViewModels.CustomFields;

/// <summary>
/// The right side of the dialog: the selected field, or a new one, with its staged changes.
/// </summary>
public sealed partial class CustomFieldEditorViewModel : ViewModelBase
{
    private readonly Localizer localizer;
    private CustomFieldDefinition? original;
    private CustomFieldUsage usage;

    /// <summary>
    /// Initializes a new instance of the <see cref="CustomFieldEditorViewModel"/> class.
    /// </summary>
    /// <param name="localizer">The localizer.</param>
    /// <param name="definition">The field, or <see langword="null"/> for a new one.</param>
    /// <param name="usage">How many items have values.</param>
    public CustomFieldEditorViewModel(Localizer localizer, CustomFieldDefinition? definition, CustomFieldUsage usage)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(usage);

        this.localizer = localizer;
        this.usage = usage;
        original = definition;
        Types = [.. Enum.GetValues<CustomFieldType>().Select(type => new CustomFieldTypeOption(type, CustomFieldTexts.Type(localizer, type), localizer.Get($"CustomFields_TypeLine_{type}")))];
        Name = definition?.Field.Name ?? string.Empty;
        SelectedType = Types.First(option => option.Type == (definition?.Field.Type ?? CustomFieldType.Text));
        Unit = definition?.Field.Unit ?? string.Empty;
        foreach (var choice in definition?.Choices ?? [])
        {
            Choices.Add(Row(choice.Id, choice.Name));
        }

        Choices.CollectionChanged += OnChoicesChanged;
    }

    /// <summary>
    /// Gets the field, or <see langword="null"/> while it is new.
    /// </summary>
    public Id<CustomField>? FieldId => original?.Field.Id;

    /// <summary>
    /// Gets the field as saved, or <see langword="null"/> while it is new.
    /// </summary>
    public CustomFieldDefinition? Original => original;

    /// <summary>
    /// Gets a value indicating whether the field is new.
    /// </summary>
    public bool IsNew => original is null;

    /// <summary>
    /// Gets the save button's text.
    /// </summary>
    public string SaveText => localizer.Get(IsNew ? "CustomFields_Add" : "CustomFields_Save");

    /// <summary>
    /// Gets the types.
    /// </summary>
    public IReadOnlyList<CustomFieldTypeOption> Types { get; }

    /// <summary>
    /// Gets the choices as they will be saved.
    /// </summary>
    public ObservableCollection<CustomFieldChoiceRow> Choices { get; } = [];

    /// <summary>
    /// Gets or sets the name.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    public partial string Name { get; set; }

    /// <summary>
    /// Gets or sets the type.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    [NotifyPropertyChangedFor(nameof(ShowUnit))]
    [NotifyPropertyChangedFor(nameof(ShowChoices))]
    [NotifyPropertyChangedFor(nameof(ShowStars))]
    public partial CustomFieldTypeOption SelectedType { get; set; }

    /// <summary>
    /// Gets or sets the unit of a number.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    public partial string Unit { get; set; }

    /// <summary>
    /// Gets or sets the choice being typed.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    public partial string NewChoice { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets what is wrong with the name.
    /// </summary>
    [ObservableProperty]
    public partial string? NameError { get; set; }

    /// <summary>
    /// Gets or sets what is wrong with the unit.
    /// </summary>
    [ObservableProperty]
    public partial string? UnitError { get; set; }

    /// <summary>
    /// Gets or sets what is wrong with a choice.
    /// </summary>
    [ObservableProperty]
    public partial string? ChoiceError { get; set; }

    /// <summary>
    /// Gets or sets what a type change does with the values.
    /// </summary>
    [ObservableProperty]
    public partial string? TypeCheckText { get; set; }

    /// <summary>
    /// Gets or sets the items whose values don't fit the chosen type.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShowItems))]
    public partial CustomFieldTypeCheck? NotFitting { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the chosen type is still being checked, or can't be taken.
    /// </summary>
    [ObservableProperty]
    public partial bool IsTypeBlocked { get; set; }

    /// <summary>
    /// Gets a value indicating whether the items that don't fit can be shown.
    /// </summary>
    public bool CanShowItems => NotFitting is { NotFitting.Count: > 0 };

    /// <summary>
    /// Gets a value indicating whether the type has a unit.
    /// </summary>
    public bool ShowUnit => SelectedType.Type == CustomFieldType.Number;

    /// <summary>
    /// Gets a value indicating whether the type has choices.
    /// </summary>
    public bool ShowChoices => SelectedType.Type == CustomFieldType.Choice;

    /// <summary>
    /// Gets a value indicating whether the type shows stars.
    /// </summary>
    public bool ShowStars => SelectedType.Type == CustomFieldType.Rating;

    /// <summary>
    /// Gets a value indicating whether there is anything to save.
    /// </summary>
    public bool IsDirty
    {
        get
        {
            // A choice still being typed, or a rename that was refused, would be lost without a question.
            if (ShowChoices && (NewChoice.Trim().Length > 0 || Choices.Any(row => row.IsRenaming && row.EditName.Trim() != row.Name)))
            {
                return true;
            }

            if (original is null)
            {
                return Name.Length > 0 || Unit.Length > 0 || Choices.Count > 0 || SelectedType.Type != CustomFieldType.Text;
            }

            return Name != original.Field.Name
                || SelectedType.Type != original.Field.Type
                || (ShowUnit && Unit != (original.Field.Unit ?? string.Empty))
                || (ShowChoices && !Choices.Select(choice => (choice.Id, choice.Name)).SequenceEqual(original.Choices.Select(choice => ((Id<CustomFieldChoice>?)choice.Id, choice.Name))));
        }
    }

    /// <summary>
    /// Forgets the errors of the last attempt.
    /// </summary>
    public void ClearErrors()
    {
        NameError = null;
        UnitError = null;
        ChoiceError = null;
    }

    /// <summary>
    /// Shows why a change was refused next to the input it is about.
    /// </summary>
    /// <param name="error">The code.</param>
    /// <param name="name">The name the text is about.</param>
    /// <param name="limit">The limit.</param>
    /// <returns>Whether an input takes it.</returns>
    public bool ShowError(CustomFieldErrorCode error, string? name, int? limit)
    {
        var text = CustomFieldTexts.Error(localizer, error, name, limit);
        switch (error)
        {
            case CustomFieldErrorCode.NameEmpty or CustomFieldErrorCode.NameTooLong or CustomFieldErrorCode.NameInvalidCharacter
                or CustomFieldErrorCode.NameBuiltIn or CustomFieldErrorCode.NameTaken:
                NameError = text;
                return true;
            case CustomFieldErrorCode.UnitTooLong:
                UnitError = text;
                return true;
            case CustomFieldErrorCode.ChoiceEmpty or CustomFieldErrorCode.ChoiceTooLong or CustomFieldErrorCode.ChoiceInvalidCharacter
                or CustomFieldErrorCode.ChoiceTaken or CustomFieldErrorCode.TooManyChoices:
                ChoiceError = text;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Takes the field as it is now saved, keeping what is staged: after a choice was deleted or brought back.
    /// </summary>
    /// <param name="definition">The field now.</param>
    /// <param name="now">How many items have values now.</param>
    public void Rebase(CustomFieldDefinition definition, CustomFieldUsage now)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(now);

        var known = original?.Choices.Select(choice => choice.Id).ToHashSet() ?? [];
        var saved = definition.Choices.Select(choice => choice.Id).ToHashSet();
        var before = original;
        usage = now;
        original = definition;
        if (before is not null)
        {
            // What wasn't staged follows the field: an undone type change mustn't become a staged one.
            Name = Name == before.Field.Name ? definition.Field.Name : Name;
            Unit = Unit == (before.Field.Unit ?? string.Empty) ? definition.Field.Unit ?? string.Empty : Unit;
            SelectedType = SelectedType.Type == before.Field.Type ? Types.First(option => option.Type == definition.Field.Type) : SelectedType;
        }

        foreach (var gone in Choices.Where(row => row.Id is { } id && !saved.Contains(id)).ToList())
        {
            Choices.Remove(gone);
        }

        for (var index = 0; index < definition.Choices.Count; index++)
        {
            var choice = definition.Choices[index];
            if (!known.Contains(choice.Id) && Choices.All(row => row.Id != choice.Id))
            {
                Choices.Insert(Math.Min(index, Choices.Count), Row(choice.Id, choice.Name));
            }
        }

        // Deleting a choice can move its items to another one, and an undo brings them back.
        foreach (var row in Choices)
        {
            if (row.Id is { } id)
            {
                row.Count = now.Choices.GetValueOrDefault(id);
                Describe(row);
            }
        }

        OnPropertyChanged(nameof(IsDirty));
    }

    /// <summary>
    /// Moves a choice to another place.
    /// </summary>
    /// <param name="row">The choice.</param>
    /// <param name="index">The new place.</param>
    /// <returns>Whether it moved.</returns>
    public bool MoveChoice(CustomFieldChoiceRow row, int index)
    {
        var from = Choices.IndexOf(row);
        if (from < 0 || index < 0 || index >= Choices.Count || index == from)
        {
            return false;
        }

        Choices.Move(from, index);
        return true;
    }

    /// <summary>
    /// Adds the typed choice to the list.
    /// </summary>
    [RelayCommand]
    public void AddChoice()
    {
        var name = NewChoice.Trim();
        if (name.Length == 0)
        {
            return;
        }

        if (CheckChoice(name, except: null) is { } error)
        {
            ChoiceError = error;
            return;
        }

        ChoiceError = null;
        Choices.Add(Row(null, name));
        NewChoice = string.Empty;
    }

    /// <summary>
    /// Starts typing a choice's new name.
    /// </summary>
    /// <param name="row">The choice.</param>
    [RelayCommand]
    public void BeginRename(CustomFieldChoiceRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        foreach (var other in Choices.Where(other => other != row && other.IsRenaming).ToList())
        {
            CommitRename(other);
        }

        row.EditName = row.Name;
        row.IsRenaming = true;
    }

    /// <summary>
    /// Takes the typed name, or says why not.
    /// </summary>
    /// <param name="row">The choice.</param>
    [RelayCommand]
    public void CommitRename(CustomFieldChoiceRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (!row.IsRenaming)
        {
            return;
        }

        var name = row.EditName.Trim();
        if (CheckChoice(name, row) is { } error)
        {
            ChoiceError = error;
            return;
        }

        ChoiceError = null;
        row.IsRenaming = false;
        row.Name = name;
        Describe(row);
        OnPropertyChanged(nameof(IsDirty));
    }

    /// <summary>
    /// Gives up the typed name.
    /// </summary>
    /// <param name="row">The choice.</param>
    [RelayCommand]
    public void CancelRename(CustomFieldChoiceRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        ChoiceError = null;
        row.IsRenaming = false;
    }

    private string? CheckChoice(string name, CustomFieldChoiceRow? except)
    {
        CustomFieldErrorCode? error = name switch
        {
            "" => CustomFieldErrorCode.ChoiceEmpty,
            { Length: > CustomFieldLimits.ChoiceLength } => CustomFieldErrorCode.ChoiceTooLong,
            _ when !CustomFieldFormat.IsChoiceName(name) => CustomFieldErrorCode.ChoiceInvalidCharacter,
            _ when Choices.Any(row => row != except && CustomField.KeyOf(row.Name) == CustomField.KeyOf(name)) => CustomFieldErrorCode.ChoiceTaken,
            _ when except is null && Choices.Count >= CustomFieldLimits.Choices => CustomFieldErrorCode.TooManyChoices,
            _ => null,
        };
        var limit = error == CustomFieldErrorCode.TooManyChoices ? CustomFieldLimits.Choices : CustomFieldLimits.ChoiceLength;
        return error is { } code
            ? CustomFieldTexts.Error(localizer, code, name, code is CustomFieldErrorCode.ChoiceTooLong or CustomFieldErrorCode.TooManyChoices ? limit : null)
            : null;
    }

    private CustomFieldChoiceRow Row(Id<CustomFieldChoice>? id, string name)
    {
        var row = new CustomFieldChoiceRow(id, name, id is { } saved && usage.Choices.TryGetValue(saved, out var count) ? count : 0, string.Empty, string.Empty, string.Empty);
        Describe(row);
        return row;
    }

    private void Describe(CustomFieldChoiceRow row)
    {
        row.AccessibleName = localizer.Format(row.Count == 1 ? "CustomFields_ChoiceRow_One" : "CustomFields_ChoiceRow_Other", row.Name, row.Count);
        row.RenameName = localizer.Format("CustomFields_RenameChoice", row.Name);
        row.DeleteName = localizer.Format("CustomFields_DeleteChoice", row.Name);
    }

    private void OnChoicesChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnPropertyChanged(nameof(IsDirty));

    partial void OnNameChanged(string value) => NameError = null;

    partial void OnUnitChanged(string value) => UnitError = null;
}
