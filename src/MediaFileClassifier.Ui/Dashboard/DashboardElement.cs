using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MediaFileClassifier.Ui.Dashboard;

/// <summary>
/// What the dashboard loads and refreshes by itself: a tile, an attention row or a part. Each has its own state, so one
/// that can't be read doesn't affect the others (E15-S05-T01).
/// </summary>
public abstract partial class DashboardElement : ObservableObject
{
    /// <summary>
    /// The shortest time between two loads unless the element says otherwise.
    /// </summary>
    public static readonly TimeSpan DefaultMinInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Initializes a new instance of the <see cref="DashboardElement"/> class.
    /// </summary>
    /// <param name="id">Unique ID, e.g. <c>library.items</c>.</param>
    /// <param name="titleKey">The resource key of the title.</param>
    /// <param name="order">The position among the elements of the same kind, in ascending order.</param>
    protected DashboardElement(string id, string titleKey, int order)
    {
        Id = id;
        TitleKey = titleKey;
        Order = order;
    }

    /// <summary>
    /// Gets the unique ID.
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// Gets the resource key of the title.
    /// </summary>
    public string TitleKey { get; }

    /// <summary>
    /// Gets the position among the elements of the same kind.
    /// </summary>
    public int Order { get; }

    /// <summary>
    /// Gets the shortest time between two loads, however often something changes.
    /// </summary>
    public TimeSpan MinInterval { get; init; } = DefaultMinInterval;

    /// <summary>
    /// Gets a value indicating whether the figures load again when the library's items, duplicate groups or analysis
    /// change. Turn it off for figures that <see cref="Follow"/> or <see cref="Every"/> keeps up to date.
    /// </summary>
    public bool FollowsItems { get; init; } = true;

    /// <summary>
    /// Gets the time after which the figures load again although nothing changed, or <see langword="null"/>.
    /// </summary>
    public TimeSpan? Every { get; init; }

    /// <summary>
    /// Gets what starts following the element's own sources while the page is visible, e.g. the health of the AI
    /// providers, or <see langword="null"/>. It gets what asks for a load, which any thread may call, and returns what
    /// ends the following.
    /// </summary>
    public Func<Action, IDisposable>? Follow { get; init; }

    /// <summary>
    /// Gets the accessible name of Try again, with the title in it, localized.
    /// </summary>
    [ObservableProperty]
    public partial string TryAgainName { get; internal set; } = string.Empty;

    /// <summary>
    /// Gets the title, localized.
    /// </summary>
    [ObservableProperty]
    public partial string Title { get; internal set; } = string.Empty;

    /// <summary>
    /// Gets how far the figures are.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoaded), nameof(HasFailed))]
    public partial DashboardElementState State { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the first load takes so long that a placeholder shows.
    /// </summary>
    [ObservableProperty]
    public partial bool ShowsPlaceholder { get; internal set; }

    /// <summary>
    /// Gets a value indicating whether the figures are there.
    /// </summary>
    public bool IsLoaded => State == DashboardElementState.Loaded;

    /// <summary>
    /// Gets a value indicating whether the figures couldn't be read.
    /// </summary>
    public bool HasFailed => State == DashboardElementState.Failed;

    /// <summary>
    /// Gets or sets what loads the figures again at once.
    /// </summary>
    internal Action? Retry { get; set; }

    /// <summary>
    /// Reads the figures without showing them yet.
    /// </summary>
    /// <param name="cancellationToken">Cancelled when the page is left.</param>
    /// <returns>What shows the figures that were read.</returns>
    internal abstract Task<Action> LoadAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Shows that the figures were read.
    /// </summary>
    internal void Succeed()
    {
        ShowsPlaceholder = false;
        State = DashboardElementState.Loaded;
    }

    /// <summary>
    /// Shows that the figures couldn't be read.
    /// </summary>
    internal virtual void Fail()
    {
        ShowsPlaceholder = false;
        State = DashboardElementState.Failed;
    }

    /// <summary>
    /// Forgets the figures, e.g. those of another library.
    /// </summary>
    internal virtual void Reset()
    {
        ShowsPlaceholder = false;
        State = DashboardElementState.Loading;
    }

    [RelayCommand]
    private void TryAgain() => Retry?.Invoke();
}

/// <summary>
/// An element with the figures it loads.
/// </summary>
/// <typeparam name="TFigures">The figures.</typeparam>
/// <param name="id">Unique ID.</param>
/// <param name="titleKey">The resource key of the title.</param>
/// <param name="order">The position among the elements of the same kind.</param>
/// <param name="load">Reads the figures, or gives <see langword="null"/> when there is nothing to show.</param>
public abstract class DashboardElement<TFigures>(string id, string titleKey, int order, Func<CancellationToken, Task<TFigures?>> load)
    : DashboardElement(id, titleKey, order)
    where TFigures : class
{
    /// <summary>
    /// Gets the figures shown, or <see langword="null"/> while there are none.
    /// </summary>
    public TFigures? Figures { get; private set; }

    /// <inheritdoc />
    internal override async Task<Action> LoadAsync(CancellationToken cancellationToken)
    {
        var loaded = await load(cancellationToken);
        return () => Set(loaded);
    }

    /// <inheritdoc />
    internal override void Reset()
    {
        base.Reset();
        Set(null);
    }

    /// <inheritdoc />
    internal override void Fail()
    {
        Set(null);
        base.Fail();
    }

    /// <summary>
    /// Shows other figures.
    /// </summary>
    /// <param name="figures">The figures, or <see langword="null"/> for none.</param>
    protected abstract void Apply(TFigures? figures);

    private void Set(TFigures? figures)
    {
        Figures = figures;
        Apply(figures);
    }
}

/// <summary>
/// How far the figures of a dashboard element are.
/// </summary>
public enum DashboardElementState
{
    /// <summary>
    /// They load for the first time.
    /// </summary>
    Loading,

    /// <summary>
    /// They are there.
    /// </summary>
    Loaded,

    /// <summary>
    /// They couldn't be read.
    /// </summary>
    Failed,
}
