using CommunityToolkit.Mvvm.ComponentModel;

namespace MediaFileClassifier.Ui.ViewModels.Guide;

/// <summary>A group or a topic of the topic list.</summary>
public sealed partial class GuideNodeViewModel(string title, string? topicId, IReadOnlyList<GuideNodeViewModel> children) : ViewModelBase
{
    /// <summary>Gets the name shown.</summary>
    public string Title { get; } = title;

    /// <summary>Gets the topic's ID, or <see langword="null"/> for a group.</summary>
    public string? TopicId { get; } = topicId;

    /// <summary>Gets a group's topics.</summary>
    public IReadOnlyList<GuideNodeViewModel> Children { get; } = children;

    /// <summary>Gets a value indicating whether this is a group.</summary>
    public bool IsGroup => TopicId is null;

    /// <summary>Gets or sets a value indicating whether a group is open.</summary>
    [ObservableProperty]
    public partial bool IsExpanded { get; set; }
}
