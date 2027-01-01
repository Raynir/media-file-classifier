using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileClassifier.Ui.ViewModels;

namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// A part of the dashboard with its own heading and visuals, such as a chart or the recent activity. It is hidden while
/// it has nothing to show.
/// </summary>
public sealed partial class DashboardPart : DashboardElement<PartFigures>
{
    private readonly Action? openLink;

    /// <summary>
    /// Initializes a new instance of the <see cref="DashboardPart"/> class.
    /// </summary>
    /// <param name="id">Unique ID, e.g. <c>activity.recent</c>.</param>
    /// <param name="titleKey">The resource key of the heading.</param>
    /// <param name="order">The position among the parts of the same place.</param>
    /// <param name="place">Where it goes.</param>
    /// <param name="content">A view model that <see cref="ViewLocator"/> maps to a view. <see cref="PartFigures.Show"/> keeps it up to date.</param>
    /// <param name="load">Loads the content, or gives <see langword="null"/> when there is nothing to show.</param>
    /// <param name="linkKey">The resource key of a link next to the heading, or <see langword="null"/>.</param>
    /// <param name="openLink">What the link opens.</param>
    public DashboardPart(
        string id,
        string titleKey,
        int order,
        DashboardPlace place,
        ViewModelBase content,
        Func<CancellationToken, Task<PartFigures?>> load,
        string? linkKey = null,
        Action? openLink = null)
        : base(id, titleKey, order, load)
    {
        Place = place;
        Content = content;
        LinkKey = linkKey;
        this.openLink = openLink;
    }

    /// <summary>
    /// Gets where it goes.
    /// </summary>
    public DashboardPlace Place { get; }

    /// <summary>
    /// Gets what it shows.
    /// </summary>
    public ViewModelBase Content { get; }

    /// <summary>
    /// Gets the resource key of the link next to the heading, or <see langword="null"/>.
    /// </summary>
    public string? LinkKey { get; }

    /// <summary>
    /// Gets the link, localized, or <see langword="null"/>.
    /// </summary>
    [ObservableProperty]
    public partial string? Link { get; internal set; }

    /// <summary>
    /// Gets the heading, which the figures may replace.
    /// </summary>
    public string Heading => Figures?.Heading ?? Title;

    /// <summary>
    /// Gets a value indicating whether the part shows.
    /// </summary>
    public bool IsShown => HasFailed || Figures is not null;

    /// <summary>
    /// Runs the link.
    /// </summary>
    [RelayCommand]
    public void OpenLink() => openLink?.Invoke();

    /// <inheritdoc />
    protected override void Apply(PartFigures? figures)
    {
        // Here, so that figures that arrive after the page was left never reach the content.
        figures?.Show?.Invoke();
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(IsShown));
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(HasFailed))
        {
            OnPropertyChanged(nameof(IsShown));
        }
        else if (e.PropertyName == nameof(Title))
        {
            OnPropertyChanged(nameof(Heading));
        }
    }
}

/// <summary>
/// Tells that a part has something to show.
/// </summary>
/// <param name="Heading">Another heading than the part's own, localized, or <see langword="null"/>.</param>
/// <param name="Show">Puts what was loaded into the content, or <see langword="null"/>.</param>
public sealed record PartFigures(string? Heading = null, Action? Show = null);

/// <summary>
/// Where a part of the dashboard goes.
/// </summary>
public enum DashboardPlace
{
    /// <summary>
    /// Between "Your library" and "Needs attention".
    /// </summary>
    Middle,

    /// <summary>
    /// After "Needs attention".
    /// </summary>
    End,
}
