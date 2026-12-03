using MediaFileClassifier.Infrastructure.Abstractions.Libraries;

namespace MediaFileClassifier.UseCases.Review.UndoReviewAction;

/// <summary>
/// The review actions of this session that can be undone (E08-S03-T04, D630): the last <see cref="Capacity"/> actions of
/// single review, grid review and the Item menu, newest on top. Kept in memory only (like D038); opening another library
/// or closing the app empties it.
/// </summary>
public sealed class ReviewUndoStack : IDisposable
{
    /// <summary>
    /// How many actions are kept; the oldest is dropped beyond it.
    /// </summary>
    public const int Capacity = 50;

    /// <summary>
    /// How many items' undo state the stack keeps in all; the oldest actions are dropped beyond it, but the newest is
    /// always kept. Bounds the memory of bulk actions (50 actions of 1,000 items would be 50,000 saved items).
    /// </summary>
    public const int ItemCapacity = 10_000;

    private readonly object gate = new();
    private readonly LinkedList<ReviewUndoEntry> entries = new();
    private readonly ILibrarySession? session;

    /// <summary>
    /// Initializes a new instance of the <see cref="ReviewUndoStack"/> class.
    /// </summary>
    /// <param name="session">Holds the open library; the stack is emptied when it changes.</param>
    public ReviewUndoStack(ILibrarySession? session = null)
    {
        this.session = session;
        if (session is not null)
        {
            session.CurrentChanged += OnLibraryChanged;
        }
    }

    /// <summary>
    /// Raised after an entry was pushed or taken, on the thread that did it.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Gets the number of actions that can be undone.
    /// </summary>
    public int Count
    {
        get
        {
            lock (gate)
            {
                return entries.Count;
            }
        }
    }

    /// <summary>
    /// Gets the action an undo would take back, e.g. for "Accepted «name» · Undo", or <see langword="null"/> if none.
    /// </summary>
    public ReviewUndoEntry? Last
    {
        get
        {
            lock (gate)
            {
                return entries.Last?.Value;
            }
        }
    }

    /// <summary>
    /// Puts an action on top.
    /// </summary>
    /// <param name="entry">The action.</param>
    public void Push(ReviewUndoEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        lock (gate)
        {
            entries.AddLast(entry);
            var snapshots = entries.Sum(kept => kept.ItemIds.Count);
            while (entries.Count > Capacity || (entries.Count > 1 && snapshots > ItemCapacity))
            {
                snapshots -= entries.First!.Value.ItemIds.Count;
                entries.RemoveFirst();
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Takes the newest action off, so it is undone once (D616: taken before it is undone; put back with
    /// <see cref="Push"/> if the undo fails).
    /// </summary>
    /// <returns>The action, or <see langword="null"/> if there is nothing to undo.</returns>
    public ReviewUndoEntry? Pop()
    {
        ReviewUndoEntry? taken;
        lock (gate)
        {
            taken = entries.Last?.Value;
            if (taken is not null)
            {
                entries.RemoveLast();
            }
        }

        if (taken is not null)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return taken;
    }

    /// <summary>
    /// Empties the stack.
    /// </summary>
    public void Clear()
    {
        bool had;
        lock (gate)
        {
            had = entries.Count > 0;
            entries.Clear();
        }

        if (had)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (session is not null)
        {
            session.CurrentChanged -= OnLibraryChanged;
        }
    }

    private void OnLibraryChanged(object? sender, EventArgs e) => Clear();
}
