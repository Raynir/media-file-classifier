using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileClassifier.Domain.Metadata;

namespace MediaFileClassifier.Ui.ViewModels.Tags;

/// <summary>
/// A name the Merge dialog can keep: one of the merged tags, or another one typed.
/// </summary>
/// <param name="tag">The tag, or <see langword="null"/> for another name.</param>
/// <param name="name">What the choice says.</param>
/// <param name="itemsText">How many items have it.</param>
/// <param name="chosen">Called when the choice is made.</param>
public sealed partial class TagChoiceViewModel(TagName? tag, string name, string? itemsText, Action<TagChoiceViewModel> chosen) : ObservableObject
{
    /// <summary>Gets the tag, or <see langword="null"/> for another name.</summary>
    public TagName? Tag { get; } = tag;

    /// <summary>Gets what the choice says.</summary>
    public string Name { get; } = name;

    /// <summary>Gets how many items have it.</summary>
    public string? ItemsText { get; } = itemsText;

    /// <summary>Gets or sets a value indicating whether this name is kept.</summary>
    [ObservableProperty]
    public partial bool IsChosen { get; set; }

    partial void OnIsChosenChanged(bool value)
    {
        if (value)
        {
            chosen(this);
        }
    }
}
