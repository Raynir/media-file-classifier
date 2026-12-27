namespace MediaFileClassifier.Domain.Metadata.History;

/// <summary>
/// Everything an item stores about one tag: the assignments of every layer and run, the user's rejection and the new AI
/// suggestion. A library-wide tag operation rewrites them all and keeps the source of each (D1171), so its undo needs
/// more than what the item showed.
/// </summary>
/// <param name="Assignments">The assignments.</param>
/// <param name="Rejection">The rejection, if any.</param>
/// <param name="Suggestion">The suggestion, if any.</param>
public sealed record TagLayers(IReadOnlyList<LayeredTag> Assignments, TagRejection? Rejection, TagSuggestion? Suggestion)
{
    /// <summary>
    /// Compares the stored rows by reference: an operation replaces a row to change it.
    /// </summary>
    /// <param name="other">The other layers.</param>
    /// <returns>Whether both hold the same rows.</returns>
    public bool HasSameRows(TagLayers? other) =>
        other is not null
        && ReferenceEquals(Rejection, other.Rejection)
        && ReferenceEquals(Suggestion, other.Suggestion)
        && Assignments.Select(tag => tag.Assignment).SequenceEqual(other.Assignments.Select(tag => tag.Assignment), ReferenceEqualityComparer.Instance);
}

/// <summary>
/// One assignment of a tag with what is needed to find its run again after a new analysis.
/// </summary>
/// <param name="Assignment">The assignment.</param>
/// <param name="Analyzer">The analyzer of its run; <see langword="null"/> for a user or file tag.</param>
/// <param name="IsOfActiveRun">Whether the run was the analyzer's active one.</param>
public sealed record LayeredTag(TagAssignment Assignment, string? Analyzer, bool IsOfActiveRun);
