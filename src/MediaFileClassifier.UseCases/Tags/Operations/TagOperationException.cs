namespace MediaFileClassifier.UseCases.Tags.Operations;

/// <summary>
/// A tag operation failed. The operation is stored as failed and can be continued or undone.
/// </summary>
public sealed class TagOperationException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TagOperationException"/> class.
    /// </summary>
    public TagOperationException()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TagOperationException"/> class.
    /// </summary>
    /// <param name="message">What went wrong.</param>
    public TagOperationException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TagOperationException"/> class.
    /// </summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public TagOperationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
