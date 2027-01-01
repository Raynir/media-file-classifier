namespace MediaFileClassifier.Infrastructure.Abstractions.Playback;

/// <summary>
/// What is wrong with an external player's arguments.
/// </summary>
public enum ExternalPlayerTemplateProblem
{
    /// <summary>Nothing.</summary>
    None,

    /// <summary>A quotation mark is missing.</summary>
    UnbalancedQuotes,

    /// <summary>A word in braces that isn't a placeholder.</summary>
    UnknownPlaceholder,

    /// <summary>The video's path isn't passed.</summary>
    MissingFile,
}

/// <summary>
/// The result of <see cref="ExternalPlayerTemplate.Check"/>.
/// </summary>
/// <param name="Problem">What is wrong.</param>
/// <param name="Placeholder">The unknown placeholder, or <see langword="null"/>.</param>
public sealed record ExternalPlayerTemplateCheck(ExternalPlayerTemplateProblem Problem, string? Placeholder = null)
{
    /// <summary>
    /// Gets a value indicating whether a valid template passes the time; without it the video opens at the start.
    /// </summary>
    public bool HasTime { get; init; }
}
