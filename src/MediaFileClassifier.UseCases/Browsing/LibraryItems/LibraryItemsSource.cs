using MediaFileClassifier.Domain.Identity;
using MediaFileClassifier.Domain.Media;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.UseCases.Libraries.CheckFolderAvailability;
using MediatR;

namespace MediaFileClassifier.UseCases.Browsing.LibraryItems;

/// <summary>
/// The M1 result source (E14-S01-T02): the open library's items in the selected <see cref="Scope"/> (E13-S02), newest
/// first. It follows the session, so it reports a change when a library opens or closes, when the scope changes, and
/// whenever the open library's items change or a folder goes Offline or comes back (E14-S07-T04). Excluded items
/// aren't shown (D048).
/// </summary>
public sealed class LibraryItemsSource : IMediaResultSource
{
    private readonly ISender sender;
    private readonly ILibrarySession session;
    private readonly TimeProvider clock;
    private readonly Lock syncRoot = new();
    private IMediaItemRepository? watched;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryItemsSource"/> class.
    /// </summary>
    /// <param name="sender">Sends the queries.</param>
    /// <param name="session">Holds the open library.</param>
    /// <param name="clock">The clock, for Recently imported.</param>
    /// <param name="folderStatus">Tells when a folder went Offline or came back, or <see langword="null"/>.</param>
    public LibraryItemsSource(ISender sender, ILibrarySession session, TimeProvider clock, FolderStatusChanges? folderStatus = null)
    {
        this.sender = sender;
        this.session = session;
        this.clock = clock;
        session.CurrentChanged += (_, _) => Watch();
        if (folderStatus is not null)
        {
            folderStatus.Changed += OnItemsChanged;
        }

        Watch();
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <summary>
    /// Gets or sets the scope the results come from: the selected navigation entry (E13-S02). Changing it raises
    /// <see cref="Changed"/>.
    /// </summary>
    public BrowseScope Scope
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (field == value)
            {
                return;
            }

            field = value;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    = BrowseScope.All;

    /// <inheritdoc />
    public object ResultsKey => Subject;

    /// <summary>
    /// Gets the filter of the selected <see cref="Scope"/>, as of now.
    /// </summary>
    public MediaItemFilter CurrentFilter => Filter;

    /// <summary>
    /// Gets what the results are of: the scope in the open library. It stays equal when only items changed.
    /// </summary>
    internal (BrowseScope Scope, object? Library) Subject => (Scope, watched);

    private MediaItemFilter Filter => Scope.ToFilter(clock.GetUtcNow());

    /// <inheritdoc />
    public Task<int> CountAsync(CancellationToken cancellationToken) => sender.Send(new CountLibraryItemsQuery(Filter), cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<MediaItemSummary>> GetPageAsync(int offset, int limit, CancellationToken cancellationToken) =>
        sender.Send(new GetLibraryItemsPageQuery(offset, limit, Filter), cancellationToken);

    /// <inheritdoc />
    public Task<int> PositionOfAsync(Id<MediaItem> itemId, CancellationToken cancellationToken) =>
        sender.Send(new GetLibraryItemPositionQuery(itemId, Filter), cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<Id<MediaItem>>> GetIdsAsync(int offset, int limit, Id<MediaItem>? newest, CancellationToken cancellationToken) =>
        sender.Send(new GetLibraryItemIdsQuery(offset, limit, newest, Filter), cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlySet<Id<MediaItem>>> GetExistingIdsAsync(IReadOnlyCollection<Id<MediaItem>> ids, CancellationToken cancellationToken) =>
        sender.Send(new GetExistingLibraryItemsQuery(ids), cancellationToken);

    private void Watch()
    {
        lock (syncRoot)
        {
            var items = session.Current?.Items;
            if (ReferenceEquals(items, watched))
            {
                return;
            }

            if (watched is not null)
            {
                watched.Changed -= OnItemsChanged;
            }

            watched = items;
            if (watched is not null)
            {
                watched.Changed += OnItemsChanged;
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnItemsChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);
}
