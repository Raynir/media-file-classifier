using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Metadata.CustomFields;

namespace MediaFileClassifier.Infrastructure.DataAccess.CustomFields;

/// <summary>
/// The choices of a field while values are converted to it: finds one by its name, ignoring case, or adds it.
/// </summary>
internal sealed class ChoiceList
{
    private readonly Dictionary<string, CustomFieldValue> byName = [];
    private readonly HashSet<string> added = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="ChoiceList"/> class.
    /// </summary>
    /// <param name="existing">The choices the field has.</param>
    /// <param name="names">Names to add after them, in order.</param>
    public ChoiceList(IEnumerable<CustomFieldChoice> existing, IEnumerable<string>? names = null)
    {
        foreach (var choice in existing)
        {
            byName[choice.NameKey] = CustomFieldValue.FromChoice(choice.Id, choice.Name);
        }

        foreach (var name in names ?? [])
        {
            Get(name);
            Listed.Add(name);
        }
    }

    /// <summary>
    /// Gets the number of choices.
    /// </summary>
    public int Count => byName.Count;

    private List<string> Listed { get; } = [];

    /// <summary>
    /// Gives the choice with a name.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>The existing or new choice.</returns>
    public CustomFieldValue Get(string name)
    {
        var key = CustomField.KeyOf(name);
        if (!byName.TryGetValue(key, out var value))
        {
            value = CustomFieldValue.FromChoice(Id<CustomFieldChoice>.New(), name);
            byName.Add(key, value);
            added.Add(key);
        }

        return value;
    }

    /// <summary>
    /// Gives the rows of the choices added: those listed by the caller first, then those found in values, by name.
    /// </summary>
    /// <param name="fieldId">The field.</param>
    /// <param name="comparer">The order of the names.</param>
    /// <param name="after">The highest position in use, or -1.</param>
    /// <returns>The rows.</returns>
    public IReadOnlyList<CustomFieldChoice> TakeAdded(Id<CustomField> fieldId, IComparer<string?> comparer, int after)
    {
        var listed = Listed.Select(CustomField.KeyOf).Distinct().Where(added.Contains).ToList();
        var ordered = listed.Concat(added.Except(listed).OrderBy(key => byName[key].ChoiceName, comparer));
        return
        [
            .. ordered.Select((key, index) => new CustomFieldChoice
            {
                Id = byName[key].ChoiceId!.Value,
                FieldId = fieldId,
                Name = byName[key].ChoiceName!,
                Position = after + 1 + index,
            }),
        ];
    }
}
