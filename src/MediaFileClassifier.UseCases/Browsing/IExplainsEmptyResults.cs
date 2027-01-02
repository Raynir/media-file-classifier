namespace MediaFileClassifier.UseCases.Browsing;

/// <summary>
/// Why there's nothing to show (MFC-1231).
/// </summary>
public enum EmptyResultsReason
{
    /// <summary>The library has no media.</summary>
    EmptyLibrary,

    /// <summary>The scope has media, but the search or the filters match none of it.</summary>
    NoMatch,

    /// <summary>The library has media, but the scope has none.</summary>
    EmptyScope,

    /// <summary>The library has media, but none is a favorite, in the Favorites view.</summary>
    NoFavorites,
}

/// <summary>
/// Results that can say why there are none.
/// </summary>
public interface IExplainsEmptyResults
{
    /// <summary>
    /// Says why the results are empty. Only meaningful when their count is zero.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The reason.</returns>
    Task<EmptyResultsReason> GetEmptyReasonAsync(CancellationToken cancellationToken);
}
