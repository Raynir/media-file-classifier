namespace MediaFileClassifier.Domain.Tags;

/// <summary>
/// How far a <see cref="TagOperation"/> is. The numbers are stored: never renumber them.
/// </summary>
public enum TagOperationState
{
    /// <summary>It never started.</summary>
    New = 0,

    /// <summary>It's changing items. It goes on after the app or the library was closed.</summary>
    Running = 1,

    /// <summary>Every item is done.</summary>
    Completed = 2,

    /// <summary>The user stopped it: what was done stays, and its rules are removed.</summary>
    Stopped = 3,

    /// <summary>An error ended it: what was done stays, and its rules are removed.</summary>
    Failed = 4,

    /// <summary>It's being undone.</summary>
    Undoing = 5,

    /// <summary>Its undo was stopped or failed and can go on.</summary>
    UndoStopped = 6,

    /// <summary>It was undone.</summary>
    Undone = 7,
}
