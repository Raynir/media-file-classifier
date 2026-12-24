namespace MediaFileClassifier.Infrastructure.Abstractions.Jobs;

/// <summary>
/// Lets the user process at full speed for now, on battery and while using the computer (E05-S06). It isn't saved: it
/// lasts until it's switched off or the app closes. It doesn't change the settings, and pauses still apply.
/// </summary>
public interface IProcessingSpeedOverride
{
    /// <summary>
    /// Raised, on any thread, when <see cref="IsFullSpeed"/> changed.
    /// </summary>
    event EventHandler? FullSpeedChanged;

    /// <summary>
    /// Gets or sets a value indicating whether processing ignores the slowdowns.
    /// </summary>
    bool IsFullSpeed { get; set; }
}
