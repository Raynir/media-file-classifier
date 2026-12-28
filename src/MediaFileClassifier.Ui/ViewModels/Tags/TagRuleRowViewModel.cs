using System.Windows.Input;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Tags;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tags;

namespace MediaFileClassifier.Ui.ViewModels.Tags;

/// <summary>
/// One row of the Rules tab: the old names that lead to one tag, or one blocked name (E07-S05 design, section 6).
/// </summary>
public sealed class TagRuleRowViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TagRuleRowViewModel"/> class.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="rules">Rules with the same target, or a single block; at least one.</param>
    /// <param name="remove">Removes the row's rules, given the row.</param>
    public TagRuleRowViewModel(Localizer localizer, IReadOnlyList<TagRule> rules, ICommand remove)
    {
        RemoveCommand = remove;
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(rules);

        Sources = [.. rules.Select(rule => rule.Source).OrderBy(source => source.Value, StringComparer.CurrentCultureIgnoreCase)];
        Target = rules[0].Target;
        CreatedAt = rules.Max(rule => rule.CreatedAt);
        SourcesText = string.Join(", ", Sources.Select(source => source.Value));
        Text = Target is null ? SourcesText : localizer.Format("Tags_Rules_Arrow", SourcesText, Target.Value);
        DateText = Format.Date(CreatedAt);

        var joined = TagTexts.Join(localizer, Sources);
        AutomationName = Target is null
            ? localizer.Format("Tags_Rules_BlockedName", joined)
            : localizer.Format(Sources.Count == 1 ? "Tags_Rules_Name_One" : "Tags_Rules_Name", joined, Target.Value);
        ButtonText = localizer.Get(Target is null ? "Tags_Rules_Unblock" : "Tags_Rules_Remove");
        ButtonName = localizer.Format(Target is null ? "Tags_Rules_UnblockName" : "Tags_Rules_RemoveName", joined);
    }

    /// <summary>Gets the button's command. The row carries it, since the tab's view has no model while it's hidden.</summary>
    public ICommand RemoveCommand { get; }

    /// <summary>Gets the names the rules act on.</summary>
    public IReadOnlyList<TagName> Sources { get; }

    /// <summary>Gets the tag the names become, or <see langword="null"/> for a block.</summary>
    public TagName? Target { get; }

    /// <summary>Gets when the newest of the rules was made.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Gets the names, joined with commas.</summary>
    public string SourcesText { get; }

    /// <summary>Gets the row's text, e.g. "puppy, doggy → dog".</summary>
    public string Text { get; }

    /// <summary>Gets the date of the row.</summary>
    public string DateText { get; }

    /// <summary>Gets the row's accessible name.</summary>
    public string AutomationName { get; }

    /// <summary>Gets the button's text: Remove or Unblock.</summary>
    public string ButtonText { get; }

    /// <summary>Gets the button's accessible name.</summary>
    public string ButtonName { get; }

    /// <summary>
    /// Says whether a name in the row contains the text.
    /// </summary>
    /// <param name="text">What the user typed.</param>
    /// <returns><see langword="true"/> when an old name or the target contains it.</returns>
    public bool Matches(string text) =>
        Sources.Any(source => source.Value.Contains(text, StringComparison.CurrentCultureIgnoreCase))
        || Target?.Value.Contains(text, StringComparison.CurrentCultureIgnoreCase) == true;
}
