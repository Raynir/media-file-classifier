namespace MediaFileClassifier.Ui.Shell.Tray;

/// <summary>
/// Answers one kind of request that another process of the app sends to this running copy, such as a second start
/// (D1341). Register one for each kind; the platform head finds the copies with the same data folder and carries the request.
/// </summary>
public interface ICopyRequestHandler
{
    /// <summary>
    /// Gets the request's name, in lower case with hyphens.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Answers the request. Runs on the UI thread. The sender has let this process take the foreground.
    /// </summary>
    /// <param name="argument">What the sender added, or <see langword="null"/>. Don't trust it: check it like any input.</param>
    /// <returns>The answer, or <see langword="null"/> when this copy doesn't do it, so the sender goes on alone.</returns>
    string? Handle(string? argument);
}
