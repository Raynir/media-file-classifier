using Avalonia.Input;
using MediaFileClassifier.Domain.Collections;
using MediaFileClassifier.Domain.Identity;

namespace MediaFileClassifier.Ui.Collections;

/// <summary>
/// A collection being dragged in the navigation panel (E11-S04-T02, D707), to give it another parent. Like
/// <see cref="Browser.ItemDragPayload"/> it is shared through a static, since a drag is modal on the UI thread.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="Name">Its name.</param>
public sealed record CollectionDragPayload(Id<Collection> CollectionId, string Name)
{
    /// <summary>
    /// Gets the data format that marks a drag of a collection.
    /// </summary>
    public static DataFormat<string> Format { get; } = DataFormat.CreateStringApplicationFormat("mediafileclassifier.collection");

    /// <summary>
    /// Gets the collection being dragged now, or <see langword="null"/> when no such drag is running.
    /// </summary>
    public static CollectionDragPayload? Current { get; set; }
}

/// <summary>
/// What dropping a dragged collection on a target would do.
/// </summary>
/// <param name="IsAllowed"><see langword="false"/> when the drop is refused.</param>
/// <param name="Text">The hint shown on the target: what the drop does, or why it is refused. Empty for a drop that does nothing.</param>
public readonly record struct CollectionDropHint(bool IsAllowed, string Text);
