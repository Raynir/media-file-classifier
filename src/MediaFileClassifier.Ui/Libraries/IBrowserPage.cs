namespace MediaFileClassifier.Ui.Libraries;

/// <summary>
/// A page that <see cref="BrowserPages"/> shows in the media browser's place, such as Duplicates or Tags. Its view model
/// implements this, so the pages shown after it can leave it without knowing it.
/// </summary>
public interface IBrowserPage
{
    /// <summary>
    /// Gets a value indicating whether the navigation panel has an entry for the page. Without one, the panel
    /// highlights the entry of the browser's scope while the page is shown.
    /// </summary>
    bool HasNavigationEntry => true;

    /// <summary>
    /// Gets a value indicating whether <see cref="ConfirmLeaveAsync"/> has to run before something else takes the
    /// page's place.
    /// </summary>
    bool AsksBeforeLeaving => false;

    /// <summary>
    /// Gets a value indicating whether the details panel stays beside the page. Without it, the panel is hidden while the
    /// page is shown and comes back as it was.
    /// </summary>
    bool HasDetails => true;

    /// <summary>
    /// Asks the user whether to leave the page, e.g. about choices not applied.
    /// </summary>
    /// <returns><see langword="true"/> to go on, <see langword="false"/> to stay.</returns>
    Task<bool> ConfirmLeaveAsync() => Task.FromResult(true);

    /// <summary>
    /// Stops following the library and lets go of what was loaded. Runs when the page is left, without asking.
    /// </summary>
    void Deactivate();
}
