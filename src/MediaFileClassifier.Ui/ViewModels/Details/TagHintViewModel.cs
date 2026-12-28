using MediaFileClassifier.Domain.Tags;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Domain.Metadata.History;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.UseCases.Tags.ChangeTagRules;
using MediaFileClassifier.UseCases.Tags.GetTagOperations;
using MediatR;

namespace MediaFileClassifier.Ui.ViewModels.Details;

/// <summary>
/// The hint under a tag box when the typed tag was merged or renamed: the new name can take its place. It never blocks
/// saving. A blocked tag gets none, since the user may still add it.
/// </summary>
public sealed partial class TagHintViewModel : ViewModelBase
{
    private const int OperationsPage = 100;

    private readonly Localizer localizer;
    private readonly bool renamed;
    private readonly Action<TagHintViewModel> use;
    private readonly Action keep;

    /// <summary>
    /// Initializes a new instance of the <see cref="TagHintViewModel"/> class.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="typed">The tag as staged.</param>
    /// <param name="target">The tag it was merged into or renamed to.</param>
    /// <param name="renamed">Whether the tag was renamed rather than merged.</param>
    /// <param name="use">Stages the new name instead.</param>
    /// <param name="keep">Keeps the typed tag and hides the hint.</param>
    public TagHintViewModel(Localizer localizer, string typed, string target, bool renamed, Action<TagHintViewModel> use, Action keep)
    {
        this.localizer = localizer;
        Typed = typed;
        Target = target;
        this.renamed = renamed;
        this.use = use;
        this.keep = keep;
    }

    /// <summary>
    /// Gets the tag as staged.
    /// </summary>
    public string Typed { get; }

    /// <summary>
    /// Gets the tag that took its place.
    /// </summary>
    public string Target { get; }

    /// <summary>
    /// Gets the sentence, such as "You merged puppy into dog.".
    /// </summary>
    public string Text => localizer.Format(renamed ? "Tags_Hint_Renamed" : "Tags_Hint_Merged", Typed, Target);

    /// <summary>
    /// Gets the button that takes the new name.
    /// </summary>
    public string UseText => localizer.Format("Tags_Hint_Use", Target);

    /// <summary>
    /// Gets the button that keeps the typed tag.
    /// </summary>
    public string KeepText => localizer.Format("Tags_Hint_Keep", Typed);

    /// <summary>
    /// Looks up what the library's tag rules did to a tag.
    /// </summary>
    /// <param name="sender">Sends the use cases.</param>
    /// <param name="typed">The tag as staged.</param>
    /// <returns>The new name and whether it came from a rename, or <c>null</c> when there is nothing to hint.</returns>
    public static async Task<(string Target, bool Renamed)?> FindAsync(ISender sender, string typed)
    {
        ArgumentNullException.ThrowIfNull(sender);

        var rules = await sender.Send(new GetTagRulesQuery());
        var name = TagName.From(typed);
        if (rules.Apply(name) is not { } ruled || ruled.Tag == name)
        {
            return null;
        }

        // The rules don't say how they came about; the history does. A rule added by hand has no operation and reads as a merge.
        for (var offset = 0; ; offset += OperationsPage)
        {
            var operations = await sender.Send(new GetTagOperationsQuery(offset, OperationsPage));
            if (operations.FirstOrDefault(operation => operation.Target is not null && operation.State != TagOperationState.Undone
                && operation.Sources.Contains(name)) is { } latest)
            {
                return (ruled.Tag.Value, latest.Kind == MetadataOperationKind.TagRename);
            }

            if (operations.Count < OperationsPage)
            {
                return (ruled.Tag.Value, false);
            }
        }
    }

    /// <summary>
    /// Words the hint again after the language changed.
    /// </summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(UseText));
        OnPropertyChanged(nameof(KeepText));
    }

    [RelayCommand]
    private void Use() => use(this);

    [RelayCommand]
    private void Keep() => keep();
}
