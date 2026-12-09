namespace MediaFileClassifier.Ui.Search.Popup;

/// <summary>
/// A section of the search popup under the search box (D770, MFC-1140). A Story adds one by implementing this and
/// registering it in its module:
/// <code>services.TryAddEnumerable(ServiceDescriptor.Singleton&lt;ISearchPopupSection, RecentSearchesSection&gt;());</code>
/// <para>
/// The <see cref="SearchPopupViewModel">host</see> owns everything else: opening and closing, placement, the
/// keyboard (focus never leaves the box; Up/Down/Enter/Esc/Tab/Delete/Alt+Down, D771), the highlight across all
/// sections, headers, separators and scrolling. On each keystroke, and when the box takes focus, the host asks every
/// section whose <see cref="Modes"/> include the current mode for <see cref="GetRows"/>, in <see cref="Order"/>, and
/// shows those that return rows. With no rows from sections that <see cref="OpensPopup"/>, the popup is closed.
/// </para>
/// <para>
/// <see cref="GetRows"/> runs on the UI thread on every keystroke, so it answers from memory or a cache; the whole
/// popup has to paint within 50 ms. An exception it throws is logged and the section is left out for that keystroke.
/// </para>
/// </summary>
public interface ISearchPopupSection
{
    /// <summary>
    /// Gets the position among the sections, lowest first. Use the values of <see cref="SearchPopupOrder"/>.
    /// </summary>
    int Order { get; }

    /// <summary>
    /// Gets the header shown above the rows, localized. Empty for none (a footer).
    /// </summary>
    string Header { get; }

    /// <summary>
    /// Gets the text of an action at the right end of the header (such as "Clear all"), or <see langword="null"/> for
    /// none. It is a stop of the keyboard highlight, before the section's rows; Enter or a click runs
    /// <see cref="RunHeaderAction"/>.
    /// </summary>
    string? HeaderAction => null;

    /// <summary>
    /// Gets the modes the section appears in.
    /// </summary>
    SearchPopupMode Modes { get; }

    /// <summary>
    /// Gets a value indicating whether rows from this section open the popup. <see langword="false"/> for a footer:
    /// it shows (after a separator) only while another section has rows, and never opens the popup alone.
    /// </summary>
    bool OpensPopup => true;

    /// <summary>
    /// Gets the panel the section shows in place of the list when a row's <see cref="Activate"/> returns
    /// <see cref="SearchPopupAfter.ShowPanel"/>, or <see langword="null"/> for none.
    /// </summary>
    SearchPopupPanel? Panel => null;

    /// <summary>
    /// Returns the section's rows for the box's current text, already limited to the section's maximum.
    /// </summary>
    /// <param name="context">The box text, caret and mode.</param>
    /// <returns>The rows, or an empty list.</returns>
    IReadOnlyList<SearchPopupRow> GetRows(SearchPopupContext context);

    /// <summary>
    /// Handles a row being chosen by Enter or a click. Focus returns to the box on its own.
    /// </summary>
    /// <param name="row">One of the rows this section returned.</param>
    /// <param name="context">The box text and caret at the time.</param>
    /// <returns>What the popup does next.</returns>
    SearchPopupAfter Activate(SearchPopupRow row, SearchPopupContext context);

    /// <summary>
    /// Called when the popup closes, so a section can drop what it only showed for the open popup (an inline question).
    /// </summary>
    void Closed()
    {
    }

    /// <summary>
    /// Runs the <see cref="HeaderAction"/>. Focus returns to the box on its own.
    /// </summary>
    /// <returns>What the popup does next; <see cref="SearchPopupAfter.Refresh"/> by default, so a section can show an
    /// inline question in place of its rows.</returns>
    SearchPopupAfter RunHeaderAction() => SearchPopupAfter.Refresh;

    /// <summary>
    /// Removes a row whose <see cref="SearchPopupRow.CanRemove"/> is set (Delete on the highlighted row). The popup
    /// then asks for the rows again.
    /// </summary>
    /// <param name="row">One of the rows this section returned.</param>
    void Remove(SearchPopupRow row)
    {
    }
}
