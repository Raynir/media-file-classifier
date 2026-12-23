namespace MediaFileClassifier.Infrastructure.Abstractions.Libraries;

/// <summary>
/// Why a file of a library couldn't be written.
/// </summary>
public enum LibraryWriteProblem
{
    /// <summary>
    /// Something else; the log has the details.
    /// </summary>
    Other,

    /// <summary>
    /// The drive is full.
    /// </summary>
    NoSpace,

    /// <summary>
    /// The folder or the drive can't be written to.
    /// </summary>
    NotWritable,
}
