namespace MediaFileClassifier.Ui.ViewModels.Backups;

/// <summary>
/// Where one step of a longer task is.
/// </summary>
public enum BackupStepState
{
    /// <summary>Finished.</summary>
    Done,

    /// <summary>Running now.</summary>
    Current,

    /// <summary>Not started.</summary>
    Pending,
}

/// <summary>
/// One step in the list a backup or restore window shows.
/// </summary>
/// <param name="Label">What the step does.</param>
/// <param name="State">Where it is.</param>
/// <param name="AccessibleName">What a screen reader says.</param>
public sealed record BackupStep(string Label, BackupStepState State, string AccessibleName)
{
    /// <summary>Gets whether the step is finished.</summary>
    public bool IsDone => State == BackupStepState.Done;

    /// <summary>Gets whether the step runs now.</summary>
    public bool IsCurrent => State == BackupStepState.Current;

    /// <summary>Gets whether the step hasn't started.</summary>
    public bool IsPending => State == BackupStepState.Pending;
}
