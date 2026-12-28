using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tags;
using MediaFileClassifier.UseCases.Tags.GetTagUsage;

namespace MediaFileClassifier.Ui.ViewModels.Tags;

/// <summary>
/// The Rename dialog (E07-S05-T01). A new name that another tag has turns it into a merge.
/// </summary>
public sealed partial class RenameTagDialogViewModel : TagDialogViewModel
{
    private readonly Localizer localizer;
    private readonly IReadOnlyList<TagUsage> tags;

    /// <summary>
    /// Initializes a new instance of the <see cref="RenameTagDialogViewModel"/> class.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="tag">The tag to rename.</param>
    /// <param name="usage">Where it's used.</param>
    /// <param name="tags">Every tag of the library.</param>
    public RenameTagDialogViewModel(Localizer localizer, TagName tag, TagUsageDetails usage, IReadOnlyList<TagUsage> tags)
        : base(localizer.Format("Tags_Rename_Title", tag.Value))
    {
        ArgumentNullException.ThrowIfNull(usage);
        this.localizer = localizer;
        this.tags = tags;
        Tag = tag;
        AffectedText = usage.Counts.Items == 1
            ? localizer.Get("Tags_Rename_Affected_One")
            : localizer.Format("Tags_Rename_Affected", Format.Number(usage.Counts.Items));
        SavedSearchesText = TagTexts.SavedSearches(localizer, usage.SavedSearches);
        Suggestions = [.. tags.Where(other => other.Tag != tag).Select(other => other.Tag.Value)];
        NewName = tag.Value;
        Read();
    }

    /// <summary>Gets the tag to rename.</summary>
    public TagName Tag { get; }

    /// <summary>Gets how many items change.</summary>
    public string AffectedText { get; }

    /// <summary>Gets the warning about saved searches, or <see langword="null"/>.</summary>
    public string? SavedSearchesText { get; }

    /// <summary>Gets the names the box suggests.</summary>
    public IReadOnlyList<string> Suggestions { get; }

    /// <summary>Gets or sets the typed name.</summary>
    [ObservableProperty]
    public partial string? NewName { get; set; }

    /// <summary>Gets what's wrong with the name, or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? Error { get; private set; }

    /// <summary>Gets what says that the two tags will be merged, or <see langword="null"/>.</summary>
    [ObservableProperty]
    public partial string? ExistsText { get; private set; }

    /// <summary>Gets the main button's label: Rename or Merge.</summary>
    [ObservableProperty]
    public partial string ConfirmText { get; private set; } = string.Empty;

    /// <summary>Gets the name the tag gets, in the spelling of the tag that has it already.</summary>
    public string Target { get; private set; } = string.Empty;

    /// <inheritdoc />
    protected override bool CanConfirm => Target.Length > 0 && !string.Equals(Target, Tag.Value, StringComparison.Ordinal);

    partial void OnNewNameChanged(string? value) => Read();

    private void Read()
    {
        // The constructor sets the name before the tags are in place only through this method.
        var (name, error) = TagNameEntry.Read(localizer, NewName, tags);
        var existing = error is null ? TagNameEntry.Find(tags, name) : null;
        var merges = existing is not null && existing.Tag != Tag;
        Target = merges ? existing!.Tag.Value : name;
        Error = error;
        ExistsText = merges
            ? localizer.Format("Tags_Rename_Exists", existing!.Tag.Value, TagTexts.Items(localizer, existing.Counts.Items))
            : null;
        ConfirmText = localizer.Get(merges ? "Tags_Merge_Button" : "Tags_Rename_Button");
        ConfirmCommand.NotifyCanExecuteChanged();
    }
}
