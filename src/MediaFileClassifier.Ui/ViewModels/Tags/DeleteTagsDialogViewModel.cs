using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Ui.Localization;
using MediaFileClassifier.Ui.Tags;
using MediaFileClassifier.UseCases.Tags.GetTagUsage;

namespace MediaFileClassifier.Ui.ViewModels.Tags;

/// <summary>
/// The Delete dialog (E07-S05-T01). The block tick starts on when AI or a file gave a tag.
/// </summary>
public sealed partial class DeleteTagsDialogViewModel : TagDialogViewModel
{
    private readonly Localizer localizer;

    /// <summary>
    /// Initializes a new instance of the <see cref="DeleteTagsDialogViewModel"/> class.
    /// </summary>
    /// <param name="localizer">UI strings.</param>
    /// <param name="tags">The tags to delete.</param>
    /// <param name="usage">Where they're used.</param>
    public DeleteTagsDialogViewModel(Localizer localizer, IReadOnlyList<TagName> tags, TagUsageDetails usage)
        : base(tags.Count == 1
            ? localizer.Format("Tags_Delete_Title", tags[0].Value)
            : localizer.Format("Tags_Delete_TitleMany", Format.Number(tags.Count)))
    {
        ArgumentNullException.ThrowIfNull(usage);
        this.localizer = localizer;
        Tags = tags;
        var counts = usage.Counts;
        var parts = new (int Count, string Key)[]
        {
            (counts.FromAi, "Tags_Delete_FromAi"),
            (counts.FromUser, "Tags_Delete_Yours"),
            (counts.FromFile, "Tags_Delete_FromFile"),
        };
        BodyText = localizer.Format(
            tags.Count == 1 ? "Tags_Delete_Body_One" : "Tags_Delete_Body",
            TagTexts.Items(localizer, counts.Items),
            string.Join(", ", parts.Where(part => part.Count > 0).Select(part => localizer.Format(part.Key, Format.Number(part.Count)))));
        SavedSearchesText = TagTexts.SavedSearches(localizer, usage.SavedSearches);
        Block = counts.FromAi > 0 || counts.FromFile > 0;
    }

    /// <summary>Gets the tags to delete.</summary>
    public IReadOnlyList<TagName> Tags { get; }

    /// <summary>Gets how many items lose them, by source.</summary>
    public string BodyText { get; }

    /// <summary>Gets the warning about saved searches, or <see langword="null"/>.</summary>
    public string? SavedSearchesText { get; }

    /// <summary>Gets or sets a value indicating whether AI and file keywords may not add them again.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BlockHint))]
    public partial bool Block { get; set; }

    /// <summary>Gets what the tick means as it is.</summary>
    public string BlockHint => localizer.Get(Block ? "Tags_Delete_BlockOn" : "Tags_Delete_BlockOff");
}
