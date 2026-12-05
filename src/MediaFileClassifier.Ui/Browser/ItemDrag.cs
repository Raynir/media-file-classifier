using Avalonia.Input;
using MediaFileClassifier.UseCases.Browsing.Selection;

namespace MediaFileClassifier.Ui.Browser;

/// <summary>
/// The items being dragged from the media browser (E11-S02-T03), for the drop targets in the same window: a drag is
/// modal on the UI thread, so the grid sets what it carries and the target reads it. The items are resolved when they
/// are dropped, since a selection of many items is only a range until then.
/// </summary>
/// <param name="Selection">The dragged selection.</param>
/// <param name="Count">How many items it holds.</param>
public sealed record ItemDragPayload(ItemSelection Selection, int Count)
{
    /// <summary>
    /// Gets the data format that marks a drag of media items, so other drags (files from Explorer) are told apart.
    /// </summary>
    public static DataFormat<string> Format { get; } = DataFormat.CreateStringApplicationFormat("mediafileclassifier.items");

    /// <summary>
    /// Gets the items being dragged now, or <see langword="null"/> when no drag of items is running.
    /// </summary>
    public static ItemDragPayload? Current { get; internal set; }
}
