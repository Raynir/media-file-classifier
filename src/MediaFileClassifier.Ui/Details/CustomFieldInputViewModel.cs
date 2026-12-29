using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Metadata.EditMetadata;
using MediaFileClassifier.UseCases.Metadata.GetBulkMetadata;

namespace MediaFileClassifier.Ui.Details;

/// <summary>
/// A row of the list a choice field offers.
/// </summary>
/// <param name="Name">The text the box takes.</param>
/// <param name="Label">The text the row shows.</param>
public sealed record CustomChoiceOption(string Name, string Label)
{
    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>
/// The input of one custom field in the single or the bulk editor (E07-S06-T03). The change is staged until the editor
/// saves. A bulk editor's field whose items differ starts empty, and stays untouched while it is.
/// </summary>
public sealed partial class CustomFieldInputViewModel : ObservableObject
{
    private readonly Localizer localizer;
    private CustomFieldDefinition definition;
    private string loadedText = string.Empty;
    private int loadedStars;
    private int itemCount;
    private int itemsWithValue;
    private bool applying;

    /// <summary>
    /// Initializes a new instance of the <see cref="CustomFieldInputViewModel"/> class.
    /// </summary>
    /// <param name="definition">The field.</param>
    /// <param name="localizer">UI strings.</param>
    public CustomFieldInputViewModel(CustomFieldDefinition definition, Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(localizer);
        this.definition = definition;
        this.localizer = localizer;
        RefreshOptions();
    }

    /// <summary>Gets the field's ID.</summary>
    public Id<CustomField> Id => definition.Field.Id;

    /// <summary>Gets the field's name.</summary>
    public string Name => definition.Field.Name;

    /// <summary>Gets the field's type.</summary>
    public CustomFieldType Type => definition.Field.Type;

    /// <summary>Gets the unit of a number, or <see langword="null"/>.</summary>
    public string? Unit => Type == CustomFieldType.Number ? definition.Field.Unit : null;

    /// <summary>Gets a value indicating whether the number has a unit.</summary>
    public bool HasUnit => !string.IsNullOrEmpty(Unit);

    /// <summary>Gets a value indicating whether the field is a text of several lines.</summary>
    public bool IsText => Type == CustomFieldType.Text;

    /// <summary>Gets a value indicating whether the field is a number.</summary>
    public bool IsNumber => Type == CustomFieldType.Number;

    /// <summary>Gets a value indicating whether the field is a date.</summary>
    public bool IsDate => Type == CustomFieldType.Date;

    /// <summary>Gets a value indicating whether the field is a choice.</summary>
    public bool IsChoice => Type == CustomFieldType.Choice;

    /// <summary>Gets a value indicating whether the field is a rating.</summary>
    public bool IsRating => Type == CustomFieldType.Rating;

    /// <summary>Gets the accessible name of the input: a number with its unit.</summary>
    public string InputName => HasUnit ? localizer.Format("MyFields_NumberName", Name, Unit!) : Name;

    /// <summary>Gets the accessible name of the clear button.</summary>
    public string ClearName => localizer.Format("MyFields_Clear", Name);

    /// <summary>Gets the accessible name of the calendar button.</summary>
    public string CalendarName => localizer.Format("MyFields_PickDate", Name);

    /// <summary>Gets the accessible name of the button that opens the choices.</summary>
    public string ChoicesName => localizer.Format("MyFields_ShowChoices", Name);

    /// <summary>Gets the accessible name of the stars.</summary>
    public string RatingName => Stars > 0
        ? localizer.Format("MyFields_RatingName", Name, Stars, CustomFieldLimits.MaxRating)
        : localizer.Format("MyFields_RatingNone", Name, RatingText);

    /// <summary>Gets the rows of a choice field's list: its choices, and "Add" for a text that is none of them.</summary>
    public ObservableCollection<CustomChoiceOption> Options { get; } = [];

    /// <summary>
    /// Gets the filter of the choice list: the choices that have the typed text; all of them while the box holds one of
    /// them, so the list opened on a chosen value offers the others. The "Add" row is made of the typed text, so it shows.
    /// </summary>
    public AutoCompleteFilterPredicate<object?> ChoiceFilter => (search, item) =>
    {
        var text = search?.Trim() ?? string.Empty;
        return item is CustomChoiceOption option && (Find(text) is not null || option.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase));
    };

    /// <summary>Gets or sets the typed text of a text, number, date or choice.</summary>
    [ObservableProperty]
    public partial string Text { get; set; } = string.Empty;

    /// <summary>Gets or sets the stars of a rating; 0 is none.</summary>
    [ObservableProperty]
    public partial int Stars { get; set; }

    /// <summary>Gets a value indicating whether the selected items differ in this field.</summary>
    [ObservableProperty]
    public partial bool IsMixed { get; private set; }

    /// <summary>Gets "3 of 5 items have a value", for items that differ.</summary>
    [ObservableProperty]
    public partial string? Counts { get; private set; }

    /// <summary>Gets a value indicating whether "Clear" was chosen for items that differ.</summary>
    [ObservableProperty]
    public partial bool IsCleared { get; private set; }

    /// <summary>Gets what is wrong with the typed text, or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? Error { get; set; }

    /// <summary>Gets a value indicating whether a change is staged.</summary>
    public bool IsDirty => IsCleared || Text != loadedText || Stars != loadedStars;

    /// <summary>Gets a value indicating whether the box shows "Multiple values".</summary>
    public string Placeholder => IsMixed && !IsCleared ? localizer.Get("Bulk_MultipleValues") : string.Empty;

    /// <summary>Gets the text beside the stars.</summary>
    public string RatingText => Stars > 0
        ? Stars.ToString(CultureInfo.CurrentCulture)
        : localizer.Get(IsMixed && !IsCleared ? "Bulk_MultipleValues" : "MyFields_NoRating");

    /// <summary>Gets a value indicating whether the input has a value its ✕ can clear.</summary>
    public bool CanClearValue => IsRating ? Stars > 0 : IsChoice && Text.Length > 0;

    /// <summary>Gets a value indicating whether the values of items that differ can be cleared.</summary>
    public bool CanClearMixed => IsMixed && !IsCleared;

    /// <summary>Gets or sets the typed date for the calendar, or <see langword="null"/>.</summary>
    public DateTime? PickedDate
    {
        get => IsDate && CustomFieldFormat.TryReadDate(Text, CultureInfo.CurrentCulture, out var value)
            ? value.Date!.Value.ToDateTime(TimeOnly.MinValue)
            : null;
        set
        {
            if (value is { } day && day.Date != PickedDate)
            {
                Text = CustomFieldFormat.ToText(CustomFieldValue.FromDate(DateOnly.FromDateTime(day)), CultureInfo.CurrentCulture);
            }
        }
    }

    /// <summary>Gets the month the calendar opens on: the typed date's, or this one.</summary>
    public DateTime CalendarMonth => PickedDate ?? DateTime.Today;

    /// <summary>Gets the stored text of a text or choice, for the "Why it matched" card.</summary>
    internal string? StoredText => IsText || IsChoice ? loadedText : null;

    /// <summary>
    /// Takes a changed definition of the same field: a new name, unit or choices.
    /// </summary>
    /// <param name="next">The definition, of the same type.</param>
    internal void Redefine(CustomFieldDefinition next)
    {
        // A choice picked and not saved yet follows a rename, and goes with a delete: saving its old name would add it again.
        var picked = IsChoice && IsDirty ? Find(Text.Trim()) : null;
        definition = next;
        if (picked is not null)
        {
            var now = next.Choices.FirstOrDefault(choice => choice.Id == picked.Id);
            if (now is null)
            {
                Discard();
            }
            else
            {
                Text = now.Name;
            }
        }

        RefreshOptions();
        Validate();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// Shows one item's value. A staged change is dropped unless it is kept.
    /// </summary>
    /// <param name="value">The value, or <see langword="null"/>.</param>
    /// <param name="keepStaged">Whether a staged change stays.</param>
    /// <returns>Whether the stored value changed under a staged change.</returns>
    internal bool Load(CustomFieldValue? value, bool keepStaged = false) => Rebase(value, mixed: false, withValue: 0, count: 0, keepStaged);

    /// <summary>
    /// Shows what a selection has in the field.
    /// </summary>
    /// <param name="view">The aggregate, or <see langword="null"/> if no item has a value.</param>
    /// <param name="count">The number of selected items.</param>
    /// <param name="keepStaged">Whether a staged change stays.</param>
    internal void LoadBulk(BulkCustomFieldView? view, int count, bool keepStaged = false) =>
        Rebase(view?.Shared, view?.IsMixed == true, view?.ItemsWithValue ?? 0, count, keepStaged);

    /// <summary>Drops the staged change.</summary>
    internal void Discard()
    {
        applying = true;
        IsCleared = false;
        Text = loadedText;
        Stars = loadedStars;
        applying = false;
        Error = null;
        Notify();
    }

    /// <summary>Gets the edit the staged change makes, or <see langword="null"/> for none or a wrong text.</summary>
    /// <returns>The edit.</returns>
    internal MetadataEdit? ToEdit()
    {
        if (!IsDirty || Error is not null)
        {
            return null;
        }

        var text = Text.Trim();
        if (IsRating)
        {
            return new MetadataEdit.SetCustomField(Id, Stars > 0 ? CustomFieldValue.FromRating(Stars) : null);
        }

        if (text.Length == 0)
        {
            return new MetadataEdit.SetCustomField(Id, null);
        }

        switch (Type)
        {
            case CustomFieldType.Choice:
                return new MetadataEdit.SetCustomChoice(Id, text);
            case CustomFieldType.Number:
                return CustomFieldFormat.TryReadNumber(text, CultureInfo.CurrentCulture, out var number) ? new MetadataEdit.SetCustomField(Id, number) : null;
            case CustomFieldType.Date:
                return CustomFieldFormat.TryReadDate(text, CultureInfo.CurrentCulture, out var date) ? new MetadataEdit.SetCustomField(Id, date) : null;
            default:
                return new MetadataEdit.SetCustomField(Id, CustomFieldValue.FromText(text));
        }
    }

    /// <summary>Raises the changes of the labels, after the language changed.</summary>
    internal void RefreshLabels()
    {
        RefreshOptions();
        Validate();
        OnPropertyChanged(string.Empty);
    }

    partial void OnTextChanged(string value)
    {
        if (applying)
        {
            return;
        }

        if (IsCleared && value.Length > 0)
        {
            IsCleared = false;
        }

        RefreshOptions();
        Validate();
        Notify();
    }

    partial void OnStarsChanged(int value)
    {
        if (applying)
        {
            return;
        }

        if (IsCleared && value > 0)
        {
            IsCleared = false;
        }

        Notify();
    }

    // Removes the value from every item: of items that differ too, which an empty box alone doesn't say.
    [RelayCommand]
    private void Clear()
    {
        Text = string.Empty;
        Stars = 0;
        IsCleared = IsMixed;
        Notify();
    }

    [RelayCommand]
    private void Undo() => Discard();

    private bool Rebase(CustomFieldValue? value, bool mixed, int withValue, int count, bool keepStaged)
    {
        var keep = keepStaged && IsDirty;
        var text = value is null || value.Type == CustomFieldType.Rating ? string.Empty : CustomFieldFormat.ToText(value, CultureInfo.CurrentCulture);
        var stars = value?.Rating ?? 0;
        var changed = text != loadedText || stars != loadedStars;
        loadedText = text;
        loadedStars = stars;
        itemsWithValue = withValue;
        itemCount = count;
        IsMixed = mixed;
        Counts = mixed ? localizer.Format("Bulk_Field_Counts", Format.Number(itemsWithValue), Format.Number(itemCount)) : null;
        if (keep)
        {
            RefreshOptions();
            Notify();
        }
        else
        {
            Discard();
            RefreshOptions();
        }

        return keep && changed;
    }

    private void Validate()
    {
        var text = Text.Trim();
        var culture = CultureInfo.CurrentCulture;
        Error = text.Length == 0 ? null : Type switch
        {
            CustomFieldType.Text when text.Length > CustomFieldLimits.TextLength =>
                localizer.Format("MyFields_Error_TooLong", Format.Number(CustomFieldLimits.TextLength)),
            CustomFieldType.Number when !CustomFieldFormat.TryReadNumber(text, culture, out _) =>
                localizer.Format("MyFields_Error_Number", 12.5.ToString(culture)),
            CustomFieldType.Date when !CustomFieldFormat.TryReadDate(text, culture, out _) =>
                localizer.Format("MyFields_Error_Date", new DateTime(DateTime.Today.Year, 12, 24).ToString("d", culture)),
            CustomFieldType.Choice when text.Length > CustomFieldLimits.ChoiceLength =>
                localizer.Format("MyFields_Error_TooLong", CustomFieldLimits.ChoiceLength),
            CustomFieldType.Choice when !CustomFieldFormat.IsChoiceName(text) => localizer.Get("CustomFields_Error_ChoiceInvalidCharacter"),
            CustomFieldType.Choice when definition.Choices.Count >= CustomFieldLimits.Choices && Find(text) is null =>
                localizer.Format("CustomFields_Error_TooManyChoices", CustomFieldLimits.Choices),
            _ => null,
        };
    }

    private CustomFieldChoice? Find(string name) =>
        definition.Choices.FirstOrDefault(choice => string.Equals(choice.Name, name, StringComparison.OrdinalIgnoreCase));

    // The choices are kept and only the "Add" row is replaced, so the open list doesn't lose its place while typing.
    private void RefreshOptions()
    {
        if (!IsChoice)
        {
            return;
        }

        var names = definition.Choices.OrderBy(choice => choice.Position).Select(choice => choice.Name).ToList();
        if (!Options.Take(names.Count).Select(option => option.Name).SequenceEqual(names))
        {
            Options.Clear();
            foreach (var name in names)
            {
                Options.Add(new CustomChoiceOption(name, name));
            }
        }

        var text = Text.Trim();
        var add = text.Length > 0 && Find(text) is null && CustomFieldFormat.IsChoiceName(text)
            ? new CustomChoiceOption(text, localizer.Format("MyFields_AddChoice", text))
            : null;
        var current = Options.Count > names.Count ? Options[^1] : null;
        if (add == current)
        {
            return;
        }

        if (current is not null)
        {
            Options.RemoveAt(Options.Count - 1);
        }

        if (add is not null)
        {
            Options.Add(add);
        }
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(Placeholder));
        OnPropertyChanged(nameof(RatingText));
        OnPropertyChanged(nameof(RatingName));
        OnPropertyChanged(nameof(CanClearValue));
        OnPropertyChanged(nameof(CanClearMixed));
        OnPropertyChanged(nameof(PickedDate));
        OnPropertyChanged(nameof(CalendarMonth));
    }
}
