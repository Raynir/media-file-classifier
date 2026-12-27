namespace MediaFileClassifier.Domain.Tags;

/// <summary>
/// What a <see cref="TagOperation"/> waits to do. The numbers are stored: never renumber them.
/// </summary>
public enum TagOperationAction
{
    /// <summary>To start or to go on.</summary>
    Run = 1,

    /// <summary>To be undone.</summary>
    Undo = 2,
}
