namespace MediaFileClassifier.Ui.Search.Popup;

/// <summary>
/// The reserved <see cref="ISearchPopupSection.Order"/> values (D770, D772). Sections show in ascending order.
/// </summary>
public static class SearchPopupOrder
{
    /// <summary>
    /// Recent searches (E09-S08).
    /// </summary>
    public const int Recent = 100;

    /// <summary>
    /// Tag suggestions (E09-S07).
    /// </summary>
    public const int Tags = 200;

    /// <summary>
    /// Person suggestions (E09-S07, once people exist).
    /// </summary>
    public const int People = 210;

    /// <summary>
    /// Collection suggestions (E09-S07).
    /// </summary>
    public const int Collections = 220;

    /// <summary>
    /// Saved searches (E09-S09).
    /// </summary>
    public const int Saved = 300;

    /// <summary>
    /// The footer, always last (E09-S10).
    /// </summary>
    public const int Footer = 900;
}
